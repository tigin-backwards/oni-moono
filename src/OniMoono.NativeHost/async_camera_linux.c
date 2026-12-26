/* The Linux async camera's display thread (docs/tweaks/smooth-camera.md): async-camera.cpp's, the
 * Windows one's, on Vulkan. It never enters .NET: the game's managed threads can all be
 * suspended (a blocking collection, a long frame, an autosave) and the view keeps moving.
 *
 * It has a Vulkan device of its own on the game's GPU, so its own queue: nothing it waits for can
 * be held by a suspended managed thread (the Vulkan queue takes a managed lock around each submit,
 * and the game's GPUs offer one graphics queue: lavapipe, RADV, ANV). While it runs it owns the
 * window's swapchain (the presenter gives its own up first) and presents every picture, game
 * frames too.
 *
 * Each game frame the presenter thread (VkNativeCamera.cs) copies the frame's layers into the
 * handover image, which this side makes and exports as an opaque descriptor and the game's device
 * imports: the layout of async-camera.cpp's shared texture (world, sky, HUD, coverage reference,
 * guard, pointer, clean history). Synchronization is on the CPU, as lavapipe has no external
 * semaphores: the presenter calls moono_camera_acquire before its submission writes the image
 * (this side's last read of it is done), waits for that submission's fence, then calls
 * moono_camera_handover, which records the copies and separations into this side's private images
 * on its queue. Both calls run in native code, so a mutex they take is never held by a suspended
 * thread. The display pass is the HLSL's in SPIR-V (async-camera.glsl).
 *
 * Pointer and drag between game frames come from the X server on a connection of its own (XCB,
 * whose errors come back as replies rather than through the game's Xlib error handler, which is
 * managed); under Wayland there is no such query and the view follows the last frame's grip.
 *
 * Outside the sandbox, raw input steers the thread as the sandbox's launcher does (the end of this
 * file, "Raw input outside the sandbox"; CameraInput.cs): X11 and XWayland windows. */
#define _GNU_SOURCE
#define VK_NO_PROTOTYPES
#include <vulkan/vulkan.h>
#include <dlfcn.h>
#include <errno.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/uio.h>
#include <time.h>
#include <unistd.h>
#include "async_camera_model.h"
#include "async_camera_metrics.h"
#include "async_camera_input.h"
#include "async-camera-spirv.h"

#define EXPORT __attribute__((visibility("default")))
#define FORMAT VK_FORMAT_R8G8B8A8_UNORM
#define SLOTS 2
#define MAX_IMAGES 8
#define SETS_PER_POOL 16

/* What the presenter passes to moono_camera_start (VkNativeCamera.StartInfo). */
typedef struct {
    int size, frameSize, viewSize, queueFamily;
    void *instance, *physical;
    uint64_t surface, x11Window;
} CameraStartInfo;

/* The handover image as made (moono_camera_target, VkNativeCamera.Target): `fd` a new opaque
 * descriptor for the presenter to import (it owns it), -1 when the image is unchanged. */
typedef struct {
    int fd, width, height, memoryType;
    uint64_t allocationSize;
    int serial, pad;
} CameraTarget;

#define VK_INSTANCE_FUNCTIONS(X) \
    X(vkGetDeviceProcAddr) X(vkCreateDevice) X(vkGetPhysicalDeviceMemoryProperties) X(vkGetPhysicalDeviceProperties) \
    X(vkGetPhysicalDeviceSurfaceSupportKHR) X(vkGetPhysicalDeviceSurfaceCapabilitiesKHR) X(vkGetPhysicalDeviceSurfaceFormatsKHR) \
    X(vkEnumerateDeviceExtensionProperties) X(vkGetPhysicalDeviceFeatures2)
#define VK_DEVICE_FUNCTIONS(X) \
    X(vkDestroyDevice) X(vkGetDeviceQueue) X(vkCreateCommandPool) X(vkDestroyCommandPool) X(vkAllocateCommandBuffers) \
    X(vkResetCommandBuffer) X(vkBeginCommandBuffer) X(vkEndCommandBuffer) X(vkQueueSubmit) X(vkQueueWaitIdle) X(vkDeviceWaitIdle) \
    X(vkCreateFence) X(vkDestroyFence) X(vkWaitForFences) X(vkResetFences) X(vkCreateSemaphore) X(vkDestroySemaphore) \
    X(vkCreateImage) X(vkDestroyImage) X(vkGetImageMemoryRequirements) X(vkAllocateMemory) X(vkFreeMemory) X(vkBindImageMemory) \
    X(vkCreateImageView) X(vkDestroyImageView) X(vkCreateBuffer) X(vkDestroyBuffer) X(vkGetBufferMemoryRequirements) \
    X(vkBindBufferMemory) X(vkMapMemory) X(vkUnmapMemory) X(vkCreateSampler) X(vkDestroySampler) X(vkCreateShaderModule) \
    X(vkDestroyShaderModule) X(vkCreateDescriptorSetLayout) X(vkDestroyDescriptorSetLayout) X(vkCreatePipelineLayout) \
    X(vkDestroyPipelineLayout) X(vkCreateGraphicsPipelines) X(vkDestroyPipeline) X(vkCreateDescriptorPool) \
    X(vkDestroyDescriptorPool) X(vkResetDescriptorPool) X(vkAllocateDescriptorSets) X(vkUpdateDescriptorSets) \
    X(vkCmdPipelineBarrier) X(vkCmdCopyImage) X(vkCmdCopyBufferToImage) X(vkCmdClearColorImage) X(vkCmdBeginRendering) \
    X(vkCmdEndRendering) X(vkCmdBindPipeline) X(vkCmdBindDescriptorSets) X(vkCmdPushConstants) X(vkCmdSetViewport) \
    X(vkCmdSetScissor) X(vkCmdDraw) X(vkCreateSwapchainKHR) X(vkDestroySwapchainKHR) X(vkGetSwapchainImagesKHR) \
    X(vkAcquireNextImageKHR) X(vkQueuePresentKHR) X(vkGetMemoryFdKHR)
/* VK_GOOGLE_display_timing, where the device has it (the refresh counts of camera_motion). */
#define VK_TIMING_FUNCTIONS(X) X(vkGetRefreshCycleDurationGOOGLE) X(vkGetPastPresentationTimingGOOGLE)

typedef struct {
#define DECLARE(name) PFN_##name name;
    VK_INSTANCE_FUNCTIONS(DECLARE)
    VK_DEVICE_FUNCTIONS(DECLARE)
    VK_TIMING_FUNCTIONS(DECLARE)
#undef DECLARE
} Vk;

/* libxcb, loaded when the window is an X11 one. */
typedef struct { unsigned int sequence; } XcbCookie;
typedef struct {
    uint8_t response_type, same_screen;
    uint16_t sequence;
    uint32_t length, root, child;
    int16_t root_x, root_y, win_x, win_y;
    uint16_t mask;
    uint8_t pad0[2];
} XcbPointerReply;
typedef struct {
    uint8_t response_type, revert_to;
    uint16_t sequence;
    uint32_t length, focus;
} XcbFocusReply;
typedef struct {
    uint8_t response_type, depth;
    uint16_t sequence;
    uint32_t length, root;
    int16_t x, y;
    uint16_t width, height, border_width;
    uint8_t pad0[2];
} XcbGeometryReply;
typedef struct {
    void *library, *connection;
    void *(*connect)(const char *, int *);
    void (*disconnect)(void *);
    int (*has_error)(void *);
    XcbCookie (*query_pointer)(void *, uint32_t);
    XcbPointerReply *(*query_pointer_reply)(void *, XcbCookie, void **);
    XcbCookie (*get_input_focus)(void *);
    XcbFocusReply *(*get_input_focus_reply)(void *, XcbCookie, void **);
    XcbCookie (*get_geometry)(void *, uint32_t);
    XcbGeometryReply *(*get_geometry_reply)(void *, XcbCookie, void **);
    uint32_t window;
} Xcb;

typedef struct {
    VkImage image;
    VkDeviceMemory memory;
    VkImageView view;
    uint32_t width, height;
} Image;

typedef struct {
    Image image;
    int generation, overlay, sky;
} CapturedMap;

typedef struct {
    Image image;
    VkBuffer staging;
    VkDeviceMemory stagingMemory;
    int pending;
} Upload;

typedef struct {
    VkCommandBuffer cb;
    VkFence fence;
    VkDescriptorPool pool;
    int submitted;
} Recording;

typedef struct Camera {
    Vk vk;
    VkInstance instance;
    VkPhysicalDevice physical;
    VkDevice device;
    VkQueue queue;
    uint32_t family;
    VkSurfaceKHR surface;
    VkPhysicalDeviceMemoryProperties memory;
    VkCommandPool pool;
    VkSampler sampler, repeatSampler;
    VkDescriptorSetLayout setLayout;
    VkPipelineLayout layout;
    VkShaderModule vertex, calibrateModule, separateModule, historyModule, guardModule, atlasModule, pixelModule, storeModule;
    VkPipeline calibrate, separate, history, guardPipeline, atlasPipeline, display, storePipeline;
    VkSampler nearestSampler;
    Image dummyStamp;
    VkFormat displayFormat;
    Image dummy;
    Xcb xcb;

    /* The handover image (moono_camera_target): made here, imported by the game's device. */
    Image shared;
    uint64_t sharedSize;
    int sharedType, sharedSerial;
    Recording handover;

    /* Swapchain (display thread). */
    VkSwapchainKHR swapchain;
    VkExtent2D extent;
    VkFormat swapchainFormat;
    uint32_t imageCount;
    VkImage images[MAX_IMAGES];
    VkImageView views[MAX_IMAGES];
    VkSemaphore renderDone[MAX_IMAGES];
    VkSemaphore acquired[SLOTS];
    Recording draws[SLOTS];
    int slot;

    /* async-camera.cpp's private pictures (under lock). */
    Image texture, foreground, key, cleanForeground, guardImage, leadImage, warning, terrainAtlas;
    Image detail[2];
    CameraPose detailPose[2];
    CapturedMap captured[2];
    int currentMap;
    Upload pendingTerrain, pendingWarning;
    VkBuffer retiredBuffers[4];
    VkDeviceMemory retiredMemory[4];
    CameraFrame cleanFrame;
    double lastAtlasUpdate;
    int newest;
    CameraPose guard, lead, historyAnchor;
    CameraPhotos photos;
    /* The world cache (async-camera.cpp's prepareCache): a wrap-around picture and its stamps. */
    Image cacheImage, cacheStamp;
    int cacheW, cacheH;
    unsigned cacheEpoch;
    float cacheDensity;
    int cachedSky;
    int textureW, textureH;
    int pointerDeltaX, pointerDeltaY;

    pthread_mutex_t lock;
    pthread_cond_t wake;
    pthread_t thread;
    int threadStarted, stopping, woken;
    atomic_int failed;
    CameraFrame frame;
    CameraPose current;
    int heldButton, dirty, first, active;
    unsigned handovers; /* so far: moono_camera_steer's frame is the one shown */
    double lastDisplayTick;
    CameraCounters counters;
    CameraMotionTracker motion;
    /* A game frame's jump the display eases out (camera_glide_start); the display thread's, as `frame`. */
    CameraGlide glide;
    /* The pose of the last picture drawn by the trajectory, and the refresh it was drawn for
     * (camera_glide_steer); 0: none yet. */
    CameraPose drawn;
    double drawnFor;
    /* drawnFor for the launcher's key events (moono_camera_drawn_for), read without the lock. */
    _Atomic double drawnForShared;
    /* Display timing (VK_GOOGLE_display_timing): which presents moved, by present ID. */
    int timing;
    uint32_t presentId, lastTimedId;
    uint64_t refreshCycle, lastTimedAt;
    uint8_t movedById[64];
} Camera;

static pthread_mutex_t viewLock = PTHREAD_MUTEX_INITIALIZER;
static CameraView displayed = { -1, 0, 0, 0, 0, 0, 0, 0, 0 };
/* Pan buttons going down whose grip is being steered (moono_camera_grip): until each is, every
 * picture drawn holds the view `displayed` gave them. Under viewLock. */
static int gripHolds;

static double seconds(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec + t.tv_nsec * 1e-9;
}

static int fail(Camera *c) { atomic_store(&c->failed, 1); return 0; }
#define OK(call) ((call) == VK_SUCCESS)

/* ---- Resources ---- */

static int memory_type(Camera *c, uint32_t bits, VkMemoryPropertyFlags want, VkMemoryPropertyFlags fallback)
{
    for (int pass = 0; pass < 2; pass++)
        for (uint32_t i = 0; i < c->memory.memoryTypeCount; i++)
            if ((bits & (1u << i)) && (c->memory.memoryTypes[i].propertyFlags & (pass ? fallback : want)) == (pass ? fallback : want))
                return (int)i;
    return -1;
}

static void barrier(Camera *c, VkCommandBuffer cb)
{
    VkMemoryBarrier m = { VK_STRUCTURE_TYPE_MEMORY_BARRIER, NULL, VK_ACCESS_MEMORY_WRITE_BIT, VK_ACCESS_MEMORY_READ_BIT | VK_ACCESS_MEMORY_WRITE_BIT };
    c->vk.vkCmdPipelineBarrier(cb, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, 1, &m, 0, NULL, 0, NULL);
}

static void transition(Camera *c, VkCommandBuffer cb, VkImage image, VkImageLayout from, VkImageLayout to,
    uint32_t srcFamily, uint32_t dstFamily)
{
    VkImageMemoryBarrier b = { VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER, NULL, VK_ACCESS_MEMORY_WRITE_BIT,
        VK_ACCESS_MEMORY_READ_BIT | VK_ACCESS_MEMORY_WRITE_BIT, from, to, srcFamily, dstFamily, image,
        { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 } };
    c->vk.vkCmdPipelineBarrier(cb, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, 0, NULL, 0, NULL, 1, &b);
}

static void destroy_image(Camera *c, Image *i)
{
    if (i->view) c->vk.vkDestroyImageView(c->device, i->view, NULL);
    if (i->image) c->vk.vkDestroyImage(c->device, i->image, NULL);
    if (i->memory) c->vk.vkFreeMemory(c->device, i->memory, NULL);
    memset(i, 0, sizeof *i);
}

/* An RGBA8 image in GENERAL layout (the transition recorded into `cb`), for sampling, drawing
 * and copies. `exported`: its memory can be exported as an opaque descriptor. */
static int make_image_format(Camera *c, VkCommandBuffer cb, Image *out, uint32_t width, uint32_t height, int exported, VkFormat format)
{
    Image next = { 0 };
    VkExternalMemoryImageCreateInfo external = { VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO, NULL, VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT };
    VkImageCreateInfo info = { VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO, exported ? &external : NULL, 0, VK_IMAGE_TYPE_2D, format,
        { width, height, 1 }, 1, 1, VK_SAMPLE_COUNT_1_BIT, VK_IMAGE_TILING_OPTIMAL,
        exported ? VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT
                 : VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT,
        VK_SHARING_MODE_EXCLUSIVE, 0, NULL, VK_IMAGE_LAYOUT_UNDEFINED };
    if (!OK(c->vk.vkCreateImage(c->device, &info, NULL, &next.image))) return 0;
    VkMemoryRequirements req;
    c->vk.vkGetImageMemoryRequirements(c->device, next.image, &req);
    int type = memory_type(c, req.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, 0);
    VkMemoryDedicatedAllocateInfo dedicated = { VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO, NULL, next.image, VK_NULL_HANDLE };
    VkExportMemoryAllocateInfo export = { VK_STRUCTURE_TYPE_EXPORT_MEMORY_ALLOCATE_INFO, &dedicated, VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT };
    VkMemoryAllocateInfo allocate = { VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, exported ? (void *)&export : NULL, req.size, (uint32_t)type };
    VkImageViewCreateInfo view = { VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO, NULL, 0, VK_NULL_HANDLE, VK_IMAGE_VIEW_TYPE_2D, format,
        { 0 }, { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 } };
    if (type < 0 || !OK(c->vk.vkAllocateMemory(c->device, &allocate, NULL, &next.memory)) ||
        !OK(c->vk.vkBindImageMemory(c->device, next.image, next.memory, 0)) ||
        (view.image = next.image, !OK(c->vk.vkCreateImageView(c->device, &view, NULL, &next.view)))) {
        destroy_image(c, &next);
        return 0;
    }
    next.width = width;
    next.height = height;
    if (exported) {
        c->sharedSize = req.size;
        c->sharedType = type;
    }
    transition(c, cb, next.image, VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_GENERAL, VK_QUEUE_FAMILY_IGNORED, VK_QUEUE_FAMILY_IGNORED);
    destroy_image(c, out); /* the caller has made sure no submitted work still reads it */
    *out = next;
    return 1;
}

/* An RGBA8 image (make_image_format). */
static int make_image(Camera *c, VkCommandBuffer cb, Image *out, uint32_t width, uint32_t height, int exported)
{
    return make_image_format(c, cb, out, width, height, exported, FORMAT);
}

static void free_buffer(Camera *c, VkBuffer *b, VkDeviceMemory *m)
{
    if (*b) c->vk.vkDestroyBuffer(c->device, *b, NULL);
    if (*m) c->vk.vkFreeMemory(c->device, *m, NULL);
    *b = VK_NULL_HANDLE;
    *m = VK_NULL_HANDLE;
}

/* A picture to upload with the next handover (camera_background, camera_warning). */
static int stage_upload(Camera *c, Upload *u, const uint8_t *pixels, uint32_t width, uint32_t height)
{
    free_buffer(c, &u->staging, &u->stagingMemory);
    u->pending = 0;
    VkDeviceSize size = (VkDeviceSize)width * height * 4;
    VkBufferCreateInfo info = { VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO, NULL, 0, size, VK_BUFFER_USAGE_TRANSFER_SRC_BIT, VK_SHARING_MODE_EXCLUSIVE, 0, NULL };
    VkBuffer staging;
    if (!OK(c->vk.vkCreateBuffer(c->device, &info, NULL, &staging))) return 0;
    u->staging = staging;
    VkMemoryRequirements req;
    c->vk.vkGetBufferMemoryRequirements(c->device, u->staging, &req);
    int type = memory_type(c, req.memoryTypeBits, VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT);
    VkMemoryAllocateInfo allocate = { VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, NULL, req.size, (uint32_t)type };
    void *mapped = NULL;
    if (type < 0 || !OK(c->vk.vkAllocateMemory(c->device, &allocate, NULL, &u->stagingMemory)) ||
        !OK(c->vk.vkBindBufferMemory(c->device, u->staging, u->stagingMemory, 0)) ||
        !OK(c->vk.vkMapMemory(c->device, u->stagingMemory, 0, size, 0, &mapped))) {
        free_buffer(c, &u->staging, &u->stagingMemory);
        return 0;
    }
    memcpy(mapped, pixels, (size_t)size);
    c->vk.vkUnmapMemory(c->device, u->stagingMemory);
    u->image.width = width;
    u->image.height = height;
    u->pending = 1;
    return 1;
}

/* Records a staged picture's upload into `into` (made at its size); its buffer is freed after
 * the next handover's fence. */
static int record_upload(Camera *c, VkCommandBuffer cb, Upload *u, Image *into)
{
    if (!u->pending) return 1;
    u->pending = 0;
    /* Draws in flight may sample the picture replaced. A pending upload without
     * a buffer clears it, so the frame falls back to its own captured map. */
    if (into->image) c->vk.vkQueueWaitIdle(c->queue);
    destroy_image(c, into);
    if (!u->staging) return 1;
    Image made = { 0 };
    if (!make_image(c, cb, &made, u->image.width, u->image.height, 0)) {
        free_buffer(c, &u->staging, &u->stagingMemory);
        return 0;
    }
    VkBufferImageCopy region = { 0, 0, 0, { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 }, { 0, 0, 0 }, { made.width, made.height, 1 } };
    c->vk.vkCmdCopyBufferToImage(cb, u->staging, made.image, VK_IMAGE_LAYOUT_GENERAL, 1, &region);
    for (int i = 0; i < 4; i++)
        if (!c->retiredBuffers[i]) {
            c->retiredBuffers[i] = u->staging;
            c->retiredMemory[i] = u->stagingMemory;
            u->staging = VK_NULL_HANDLE;
            u->stagingMemory = VK_NULL_HANDLE;
            break;
        }
    free_buffer(c, &u->staging, &u->stagingMemory);
    *into = made;
    return 1;
}

static int wait_recording(Camera *c, Recording *r)
{
    if (!r->submitted) return 1;
    if (!OK(c->vk.vkWaitForFences(c->device, 1, &r->fence, VK_TRUE, UINT64_MAX))) return fail(c);
    c->vk.vkResetFences(c->device, 1, &r->fence);
    c->vk.vkResetDescriptorPool(c->device, r->pool, 0);
    r->submitted = 0;
    return 1;
}

static int begin_recording(Camera *c, Recording *r)
{
    if (!wait_recording(c, r)) return 0;
    VkCommandBufferBeginInfo begin = { VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO, NULL, VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT, NULL };
    if (!OK(c->vk.vkResetCommandBuffer(r->cb, 0)) || !OK(c->vk.vkBeginCommandBuffer(r->cb, &begin))) return fail(c);
    /* Orders this recording after everything submitted before it on the queue. */
    barrier(c, r->cb);
    return 1;
}

/* One full-screen triangle into `target` with `pipeline`, sampling `bound` (async-camera.hlsl's
 * t0 to t7; NULL: none), with `constants`. */
static int draw_pass(Camera *c, Recording *r, VkPipeline pipeline, VkImageView target, VkImageLayout layout,
    float x, float y, float w, float h, const Image *bound[8], const CameraConstants constants)
{
    VkDescriptorSet set;
    VkDescriptorSetAllocateInfo alloc = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO, NULL, r->pool, 1, &c->setLayout };
    if (!OK(c->vk.vkAllocateDescriptorSets(c->device, &alloc, &set))) return fail(c);
    VkDescriptorImageInfo images[10];
    VkWriteDescriptorSet writes[10];
    /* The world cache at 8 and 9 for the display only (the cache pass draws into it). */
    int cache = pipeline == c->display && c->cacheW;
    for (int i = 0; i < 10; i++) {
        const Image *image = i < 8 ? (bound[i] && bound[i]->view ? bound[i] : &c->dummy) :
            i == 8 ? (cache ? &c->cacheImage : &c->dummy) : (cache ? &c->cacheStamp : &c->dummyStamp);
        images[i] = (VkDescriptorImageInfo) { i == 6 || i == 8 ? c->repeatSampler : i == 9 ? c->nearestSampler : c->sampler, image->view, VK_IMAGE_LAYOUT_GENERAL };
        writes[i] = (VkWriteDescriptorSet) { VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET, NULL, set, (uint32_t)i, 0, 1,
            VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, &images[i], NULL, NULL };
    }
    c->vk.vkUpdateDescriptorSets(c->device, 10, writes, 0, NULL);
    VkRenderingAttachmentInfo color = { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO, NULL, target, layout, 0, VK_NULL_HANDLE,
        VK_IMAGE_LAYOUT_UNDEFINED, VK_ATTACHMENT_LOAD_OP_LOAD, VK_ATTACHMENT_STORE_OP_STORE, { { { 0 } } } };
    int32_t left = (int32_t)floorf(x), top = (int32_t)floorf(y);
    VkRect2D area = { { left, top }, { (uint32_t)ceilf(x + w) - (uint32_t)left, (uint32_t)ceilf(y + h) - (uint32_t)top } };
    VkRenderingInfo rendering = { VK_STRUCTURE_TYPE_RENDERING_INFO, NULL, 0, area, 1, 0, 1, &color, NULL, NULL };
    VkViewport viewport = { x, y, w, h, 0, 1 };
    c->vk.vkCmdBeginRendering(r->cb, &rendering);
    c->vk.vkCmdBindPipeline(r->cb, VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline);
    c->vk.vkCmdBindDescriptorSets(r->cb, VK_PIPELINE_BIND_POINT_GRAPHICS, c->layout, 0, 1, &set, 0, NULL);
    c->vk.vkCmdPushConstants(r->cb, c->layout, VK_SHADER_STAGE_FRAGMENT_BIT, 0, sizeof(CameraConstants), constants);
    c->vk.vkCmdSetViewport(r->cb, 0, 1, &viewport);
    c->vk.vkCmdSetScissor(r->cb, 0, 1, &area);
    c->vk.vkCmdDraw(r->cb, 3, 1, 0, 0);
    c->vk.vkCmdEndRendering(r->cb);
    barrier(c, r->cb);
    return 1;
}

static void copy_region(Camera *c, VkCommandBuffer cb, const Image *from, int sx, int sy, const Image *to, int dx, int dy, int w, int h)
{
    if (w <= 0 || h <= 0) return;
    VkImageCopy region = { { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 }, { sx, sy, 0 }, { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 }, { dx, dy, 0 },
        { (uint32_t)w, (uint32_t)h, 1 } };
    c->vk.vkCmdCopyImage(cb, from->image, VK_IMAGE_LAYOUT_GENERAL, to->image, VK_IMAGE_LAYOUT_GENERAL, 1, &region);
}

/* ---- The handover (async-camera.cpp's publish and its helpers; under lock) ---- */

static const Image *history_image(Camera *c, const CameraFrame *f);

static int same_clean_source(Camera *c, const CameraFrame *f)
{
    const CameraFrame *s = &c->cleanFrame;
    return c->cleanForeground.view && s->generation == f->generation && s->overlay == f->overlay && s->hasSky == f->hasSky &&
        s->width == f->width && s->height == f->height && camera_same_pose(s->camera, f->camera);
}

static const Image *history_image(Camera *c, const CameraFrame *f)
{
    return !f->worldAnnotations ? &c->foreground : same_clean_source(c, f) ? &c->cleanForeground : NULL;
}

static Image *atlas(Camera *c, const CameraFrame *f)
{
    return !f->overlay && c->terrainAtlas.view ? &c->terrainAtlas : &c->captured[c->currentMap].image;
}

static int remember_detail(Camera *c, VkCommandBuffer cb, const CameraFrame *f)
{
    if (camera_past_history_anchor(f->camera, c->detailPose[c->newest])) c->newest ^= 1;
    const Image *photo = history_image(c, f);
    Image *slot = &c->detail[c->newest];
    if (!slot->image && !make_image(c, cb, slot, photo->width, photo->height, 0)) return 0;
    barrier(c, cb);
    copy_region(c, cb, photo, 0, 0, slot, 0, 0, (int)photo->width, (int)photo->height);
    barrier(c, cb);
    c->detailPose[c->newest] = f->camera;
    camera_photographed(&c->photos, c->newest, c->newest, f->worldAnnotations ? c->cleanFrame.gameFrame : f->gameFrame, f->gameFrame);
    return 1;
}

/* Refreshes the part of the stored colony that ONI drew (async-camera.cpp's refreshBackground). */
static int refresh_background(Camera *c, Recording *r, const CameraFrame *f, const Image *photo)
{
    Image *cache = atlas(c, f);
    float backgroundW = (float)cache->width, backgroundH = (float)cache->height;
    float height = 2 * f->camera.size, width = height * camera_frame_aspect(f);
    float x = (f->camera.x - width * .5f - f->mapLeft) * backgroundW / f->mapWidth;
    float y = (f->camera.y - height * .5f - f->mapBottom) * backgroundH / f->mapHeight;
    float w = width * backgroundW / f->mapWidth, h = height * backgroundH / f->mapHeight;
    float l = camera_clampf(x, 0, backgroundW), t = camera_clampf(y, 0, backgroundH);
    float rr = camera_clampf(x + w, 0, backgroundW), b = camera_clampf(y + h, 0, backgroundH);
    if (rr <= l || b <= t) return 1;
    CameraConstants cb = { x, y, f->width / w, f->height / h, 0, 0, 0, 0, (float)f->width, (float)f->height };
    const Image *bound[8] = { 0 };
    bound[4] = photo;
    return draw_pass(c, r, c->atlasPipeline, cache->view, VK_IMAGE_LAYOUT_GENERAL, l, t, rr - l, b - t, bound, cb);
}

static int resolve_foreground(Camera *c, Recording *r, const CameraFrame *f, Image *clean)
{
    int newGuard = f->newGuard && !clean && f->width >= 2 && f->height >= 2;
    int newLead = f->newLead && !clean && !f->overlay && f->leadRow >= 3 * f->height && f->width >= 2 && f->height >= 2;
    CameraConstants data = { 0 };
    data[3] = clean ? (float)f->cleanHeight : 0;
    data[8] = (float)f->width;
    data[9] = (float)f->height;
    /* The guard's pass: its references from (width, height), the light one half a picture right. */
    data[12] = (float)f->width;
    data[13] = (float)f->height;
    data[14] = (float)(f->width / 2);
    data[19] = (float)(f->hasSky * 2);
    const Image *bound[8] = { 0 };
    bound[0] = &c->shared;
    if (f->hasSky == 1 && !clean) {
        /* One fragment determines this frame's marker after ONI's lighting. */
        if (!draw_pass(c, r, c->calibrate, c->key.view, VK_IMAGE_LAYOUT_GENERAL, 0, 0, 2, 1, bound, data)) return 0;
    }
    bound[5] = &c->key;
    if (newGuard) {
        if (c->guardImage.view || make_image(c, r->cb, &c->guardImage, (uint32_t)(f->width / 2), (uint32_t)(f->height / 2), 0)) {
            if (!draw_pass(c, r, c->guardPipeline, c->guardImage.view, VK_IMAGE_LAYOUT_GENERAL, 0, 0,
                    (float)c->guardImage.width, (float)c->guardImage.height, bound, data)) return 0;
            c->guard = f->guard;
            camera_photographed(&c->photos, c->newest, CAMERA_GUARD_SLOT, f->guardFrame, f->gameFrame);
        }
    }
    if (newLead) {
        if (c->leadImage.view && (c->leadImage.width != (uint32_t)f->width || c->leadImage.height != (uint32_t)f->height)) {
            c->vk.vkQueueWaitIdle(c->queue);
            destroy_image(c, &c->leadImage);
        }
        if (c->leadImage.view || make_image(c, r->cb, &c->leadImage, (uint32_t)f->width, (uint32_t)f->height, 0)) {
            /* The guard's pass at the lead's row: its dark reference, the light one a picture to the right. */
            CameraConstants at;
            memcpy(at, data, sizeof at);
            at[12] = 0;
            at[13] = (float)f->leadRow;
            at[14] = (float)f->width;
            if (!draw_pass(c, r, c->guardPipeline, c->leadImage.view, VK_IMAGE_LAYOUT_GENERAL, 0, 0,
                    (float)f->width, (float)f->height, bound, at)) return 0;
            c->lead = f->lead;
            camera_photographed(&c->photos, c->newest, CAMERA_LEAD_SLOT, f->gameFrame, f->gameFrame);
        }
    }
    Image *destination = clean ? clean : &c->foreground;
    return draw_pass(c, r, clean ? c->history : c->separate, destination->view, VK_IMAGE_LAYOUT_GENERAL, 0, 0,
        (float)f->width, (float)f->height, bound, data);
}

static int prepare_clean_history(Camera *c, Recording *r, const CameraFrame *f)
{
    if (f->cleanHeight <= 0) return 1;
    if (!c->cleanForeground.view || f->width != c->cleanFrame.width || f->height != c->cleanFrame.height) {
        if (c->cleanForeground.view) c->vk.vkQueueWaitIdle(c->queue);
        if (!make_image(c, r->cb, &c->cleanForeground, c->foreground.width, c->foreground.height, 0)) return 1;
    }
    if (!resolve_foreground(c, r, f, &c->cleanForeground)) return 0;
    c->cleanFrame = *f;
    return 1;
}

static int matches(const CapturedMap *m, const CameraFrame *f)
{
    return m->generation == f->generation && m->overlay == f->overlay && (!m->sky || !f->hasSky || m->sky == f->hasSky);
}

/* Keeps the last two colorings for this world (async-camera.cpp's selectCapturedMap). */
static void select_captured_map(Camera *c, VkCommandBuffer cb, const CameraFrame *f)
{
    if (!matches(&c->captured[c->currentMap], f)) {
        int other = c->currentMap ^ 1;
        if (matches(&c->captured[other], f)) c->currentMap = other;
        else {
            int slot = c->captured[c->currentMap].generation == f->generation ? other : c->currentMap;
            if (!c->captured[slot].image.view && !make_image(c, cb, &c->captured[slot].image, 2048, 2048, 0) &&
                c->captured[c->currentMap].image.view)
                slot = c->currentMap; /* continue with the existing map under memory pressure */
            c->currentMap = slot;
            CapturedMap *map = &c->captured[slot];
            map->generation = f->generation;
            map->overlay = f->overlay;
            map->sky = f->hasSky;
            if (map->image.image) {
                VkClearColorValue unseen = { { 0 } };
                VkImageSubresourceRange range = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
                barrier(c, cb);
                c->vk.vkCmdClearColorImage(cb, map->image.image, VK_IMAGE_LAYOUT_GENERAL, &unseen, 1, &range);
                barrier(c, cb);
            }
        }
        c->lastAtlasUpdate = 0;
    }
    if (f->hasSky) c->captured[c->currentMap].sky = f->hasSky;
}

/* ---- The world cache (async-camera.cpp's prepareCache and storeInCache) ---- */
#define CACHE_SCREENS 3
#define CACHE_BLOCK 32

static void new_cache_epoch(Camera *c, VkCommandBuffer cb, float density)
{
    c->cacheDensity = density;
    c->cacheEpoch = c->cacheEpoch % 255 + 1;
    if (c->cacheEpoch == 1) {
        /* Every epoch was used: empty the stamps for real. */
        VkClearColorValue zero = { { 0 } };
        VkImageSubresourceRange whole = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
        c->vk.vkCmdClearColorImage(cb, c->cacheStamp.image, VK_IMAGE_LAYOUT_GENERAL, &zero, 1, &whole);
        barrier(c, cb);
    }
}

static int prepare_cache(Camera *c, VkCommandBuffer cb, const CameraFrame *f, int contentChanged)
{
    if (!f->cache || f->width < 2 || f->height < 2) {
        if (c->cacheW) {
            c->vk.vkQueueWaitIdle(c->queue);
            destroy_image(c, &c->cacheImage);
            destroy_image(c, &c->cacheStamp);
            c->cacheW = c->cacheH = 0;
        }
        return 0;
    }
    /* Past 1080 lines' pixels the cache keeps their number (112 MB) at a lower density. */
    float scale = fminf(1.f, sqrtf(1920.f * 1080 / ((float)f->width * f->height)));
    int w = ((int)(CACHE_SCREENS * f->width * scale) + CACHE_BLOCK - 1) / CACHE_BLOCK * CACHE_BLOCK;
    int h = ((int)(CACHE_SCREENS * f->height * scale) + CACHE_BLOCK - 1) / CACHE_BLOCK * CACHE_BLOCK;
    float density = f->height * scale / (2 * f->camera.size);
    if (w != c->cacheW || h != c->cacheH) {
        if (c->cacheW) c->vk.vkQueueWaitIdle(c->queue);
        c->cacheW = c->cacheH = 0;
        if (!make_image(c, cb, &c->cacheImage, (uint32_t)w, (uint32_t)h, 0) ||
            !make_image_format(c, cb, &c->cacheStamp, (uint32_t)w, (uint32_t)h, 0, VK_FORMAT_R16_UINT)) {
            destroy_image(c, &c->cacheImage);
            destroy_image(c, &c->cacheStamp);
            return 0;
        }
        c->cacheW = w;
        c->cacheH = h;
        c->cacheEpoch = 0; /* the next epoch clears */
        new_cache_epoch(c, cb, density);
    }
    else if (contentChanged || density > 1.25f * c->cacheDensity || c->cacheDensity > 1.25f * density)
        new_cache_epoch(c, cb, density);
    return 1;
}

static float wrap_in(float v, int size) { return v - size * floorf(v / size); }

/* A picture of the world at `pose` into the cache, in the up to four pieces the wrap cuts it into. */
static int store_in_cache(Camera *c, Recording *r, const Image *picture, CameraPose pose, float aspect)
{
    if (!c->cacheW || !picture || !picture->view || !pose.size) return 1;
    float u0 = (pose.x - pose.size * aspect) * c->cacheDensity, v0 = -(pose.y + pose.size) * c->cacheDensity;
    float uw = 2 * pose.size * aspect * c->cacheDensity, vh = 2 * pose.size * c->cacheDensity;
    if (uw >= c->cacheW || vh >= c->cacheH) return 1;
    CameraConstants data = { 0 };
    data[40] = u0; data[41] = v0; data[42] = uw; data[43] = vh;
    data[44] = (float)c->cacheW; data[45] = (float)c->cacheH; data[46] = (float)c->cacheEpoch;
    VkDescriptorSet set;
    VkDescriptorSetAllocateInfo alloc = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO, NULL, r->pool, 1, &c->setLayout };
    if (!OK(c->vk.vkAllocateDescriptorSets(c->device, &alloc, &set))) return fail(c);
    VkDescriptorImageInfo images[10];
    VkWriteDescriptorSet writes[10];
    for (int i = 0; i < 10; i++) {
        const Image *image = i == 2 ? picture : i == 9 ? &c->dummyStamp : &c->dummy;
        images[i] = (VkDescriptorImageInfo) { i == 6 || i == 8 ? c->repeatSampler : i == 9 ? c->nearestSampler : c->sampler, image->view, VK_IMAGE_LAYOUT_GENERAL };
        writes[i] = (VkWriteDescriptorSet) { VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET, NULL, set, (uint32_t)i, 0, 1,
            VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, &images[i], NULL, NULL };
    }
    c->vk.vkUpdateDescriptorSets(c->device, 10, writes, 0, NULL);
    VkRenderingAttachmentInfo colors[2] = {
        { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO, NULL, c->cacheImage.view, VK_IMAGE_LAYOUT_GENERAL, 0, VK_NULL_HANDLE,
          VK_IMAGE_LAYOUT_UNDEFINED, VK_ATTACHMENT_LOAD_OP_LOAD, VK_ATTACHMENT_STORE_OP_STORE, { { { 0 } } } },
        { VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO, NULL, c->cacheStamp.view, VK_IMAGE_LAYOUT_GENERAL, 0, VK_NULL_HANDLE,
          VK_IMAGE_LAYOUT_UNDEFINED, VK_ATTACHMENT_LOAD_OP_LOAD, VK_ATTACHMENT_STORE_OP_STORE, { { { 0 } } } },
    };
    VkRect2D all = { { 0, 0 }, { (uint32_t)c->cacheW, (uint32_t)c->cacheH } };
    VkRenderingInfo rendering = { VK_STRUCTURE_TYPE_RENDERING_INFO, NULL, 0, all, 1, 0, 2, colors, NULL, NULL };
    VkViewport viewport = { 0, 0, (float)c->cacheW, (float)c->cacheH, 0, 1 };
    c->vk.vkCmdBeginRendering(r->cb, &rendering);
    c->vk.vkCmdBindPipeline(r->cb, VK_PIPELINE_BIND_POINT_GRAPHICS, c->storePipeline);
    c->vk.vkCmdBindDescriptorSets(r->cb, VK_PIPELINE_BIND_POINT_GRAPHICS, c->layout, 0, 1, &set, 0, NULL);
    c->vk.vkCmdPushConstants(r->cb, c->layout, VK_SHADER_STAGE_FRAGMENT_BIT, 0, sizeof(CameraConstants), data);
    c->vk.vkCmdSetViewport(r->cb, 0, 1, &viewport);
    float a = wrap_in(u0, c->cacheW), b = wrap_in(v0, c->cacheH);
    float xs[2][2] = { { a, fminf(a + uw, (float)c->cacheW) }, { 0, a + uw - c->cacheW } };
    float ys[2][2] = { { b, fminf(b + vh, (float)c->cacheH) }, { 0, b + vh - c->cacheH } };
    for (int i = 0; i < 2; i++)
        for (int j = 0; j < 2; j++) {
            if (xs[i][1] <= xs[i][0] || ys[j][1] <= ys[j][0]) continue;
            int32_t left = (int32_t)floorf(xs[i][0]), top = (int32_t)floorf(ys[j][0]);
            VkRect2D piece = { { left, top }, { (uint32_t)ceilf(xs[i][1]) - (uint32_t)left, (uint32_t)ceilf(ys[j][1]) - (uint32_t)top } };
            c->vk.vkCmdSetScissor(r->cb, 0, 1, &piece);
            c->vk.vkCmdDraw(r->cb, 3, 1, 0, 0);
        }
    c->vk.vkCmdEndRendering(r->cb);
    barrier(c, r->cb);
    return 1;
}

/* The view's jump as a game frame replaces the trajectory, while it moves (camera_motion). */
static void count_snap(Camera *c, const CameraFrame *next, double now)
{
    if (c->first || next->generation != c->frame.generation || next->width != c->frame.width || next->height != c->frame.height) {
        c->glide.duration = 0;
        c->drawnFor = 0;
        atomic_store_explicit(&c->drawnForShared, 0, memory_order_relaxed);
        return;
    }
    camera_motion_limits(&c->motion, next->path.left, next->path.bottom, next->path.width, next->path.height, next->path.aspect);
    CameraGlide kept = c->glide;
    int handover = camera_glide_tracks_path(&c->glide, c->frame.dragButton, next->dragButton);
    if (handover == CAMERA_HANDOVER_GRIP) camera_glide_grip_zoom(&c->glide, kept, c->drawn, c->drawnFor, next->height, &next->path);
    if (handover == CAMERA_HANDOVER_GRIP || (handover == CAMERA_HANDOVER_FROM_DRAWN && !(c->drawnFor > 0))) return;
    int moving = now < c->frame.path.start + c->frame.path.duration || now < next->path.start + next->path.duration;
    const CameraPose *released = handover == CAMERA_HANDOVER_FROM_DRAWN ? &c->drawn : NULL;
    double jump;
    if (camera_glide_handover(&c->glide, &c->frame.path, &next->path, released, c->drawnFor, next->height, now, &jump))
        camera_motion_glide(&c->motion, jump, moving, next->path.flight != 0);
    else camera_motion_snap(&c->motion, jump, moving, next->path.flight != 0);
}

static int publish(Camera *c, const CameraFrame *next)
{
    Recording *r = &c->handover;
    VkCommandBuffer cb = r->cb;
    count_snap(c, next, seconds());
    /* The presenter's submission released the image to queue family EXTERNAL in GENERAL. */
    transition(c, cb, c->shared.image, VK_IMAGE_LAYOUT_GENERAL, VK_IMAGE_LAYOUT_GENERAL, VK_QUEUE_FAMILY_EXTERNAL, c->family);
    if (!record_upload(c, cb, &c->pendingWarning, &c->warning)) c->pendingWarning.pending = 0;
    int w = 2 * next->width, h = 2 * next->height;
    if (c->textureW != w || c->textureH != h) {
        /* Draws in flight may read every picture made for the old size. */
        c->vk.vkQueueWaitIdle(c->queue);
        if (!make_image(c, cb, &c->texture, (uint32_t)w, (uint32_t)h, 0) ||
            !make_image(c, cb, &c->foreground, (uint32_t)next->width, (uint32_t)next->height, 0) ||
            !make_image(c, cb, &c->key, 2, 1, 0)) return 0;
        c->guard = (CameraPose) { 0 };
        destroy_image(c, &c->guardImage);
        c->lead = (CameraPose) { 0 };
        c->photos.frames[CAMERA_LEAD_SLOT] = 0;
        destroy_image(c, &c->leadImage);
        destroy_image(c, &c->detail[0]);
        destroy_image(c, &c->detail[1]);
        c->cachedSky = 0;
        c->textureW = w;
        c->textureH = h;
    }
    int replaceTerrain = !next->overlay && c->pendingTerrain.pending;
    int contentChanged = next->generation != c->frame.generation || next->overlay != c->frame.overlay ||
        (c->cachedSky && next->hasSky && next->hasSky != c->cachedSky);
    double now = seconds();
    if (contentChanged) {
        c->guard = (CameraPose) { 0 };
        c->lead = (CameraPose) { 0 };
        c->photos.frames[CAMERA_LEAD_SLOT] = 0;
        c->cachedSky = 0;
        c->cleanFrame.camera = (CameraPose) { 0 };
    }
    if (c->first || contentChanged || c->frame.width != next->width || c->frame.height != next->height || c->frame.hasSky != next->hasSky) {
        c->detailPose[0] = c->detailPose[1] = (CameraPose) { 0 };
        c->historyAnchor = next->camera;
    }
    else if (camera_past_history_anchor(next->camera, c->historyAnchor)) {
        /* The outgoing foreground is the last rendered state of the area we are leaving. */
        if (c->frame.historyReady && history_image(c, &c->frame)) {
            if (!remember_detail(c, cb, &c->frame)) return 0;
            /* Do not record commands using an image this handover is about to retire. */
            if (!replaceTerrain && atlas(c, &c->frame)->view) {
                if (!refresh_background(c, r, &c->frame, history_image(c, &c->frame))) return 0;
                c->lastAtlasUpdate = now;
            }
        }
        c->historyAnchor = next->camera;
    }
    /* Keep the original frame for every aligned view that separates the sky. */
    int top = next->hasSky ? 0 : next->height;
    copy_region(c, cb, &c->shared, 0, top, &c->texture, 0, top, next->width, 2 * next->height - top);
    if (next->hasSky) {
        c->cachedSky = next->hasSky;
        copy_region(c, cb, &c->shared, next->width, 0, &c->texture, next->width, 0, next->width, next->height);
    }
    if (next->hasPointer)
        copy_region(c, cb, &c->shared, next->pointerLeft, 2 * next->height + next->pointerTop, &c->texture,
            next->width + next->pointerLeft, next->height + next->pointerTop,
            next->pointerRight - next->pointerLeft, next->pointerBottom - next->pointerTop);
    barrier(c, cb);
    /* Only this handover owns the shared image: resolve its references here. */
    if (!resolve_foreground(c, r, next, NULL) || !prepare_clean_history(c, r, next)) return 0;
    /* The cache takes the lead drawn with this frame, then the frame itself over it. */
    if (prepare_cache(c, cb, next, contentChanged || c->first || c->frame.hasSky != next->hasSky)) {
        float frameAspect = camera_frame_aspect(next);
        if (next->newLead && c->lead.size && c->photos.frames[CAMERA_LEAD_SLOT] == (unsigned)next->gameFrame &&
            !store_in_cache(c, r, &c->leadImage, c->lead, frameAspect)) return 0;
        if (!store_in_cache(c, r, history_image(c, next), next->camera, frameAspect)) return 0;
    }
    int cleanSample = next->historyReady && next->cleanHeight > 0 && history_image(c, next);
    if (cleanSample && !remember_detail(c, cb, next)) return 0;
    if (replaceTerrain && !record_upload(c, cb, &c->pendingTerrain, &c->terrainAtlas)) c->pendingTerrain.pending = 0;
    if (next->overlay || !c->terrainAtlas.view) select_captured_map(c, cb, next);
    if (next->historyReady && atlas(c, next)->view && (cleanSample || now - c->lastAtlasUpdate >= 2.0) && history_image(c, next)) {
        if (!refresh_background(c, r, next, history_image(c, next))) return 0;
        c->lastAtlasUpdate = now;
    }
    if (c->first || c->frame.generation != next->generation || c->frame.releaseSequence != next->releaseSequence)
        c->heldButton = 0;
    /* Back to the presenter's device. */
    transition(c, cb, c->shared.image, VK_IMAGE_LAYOUT_GENERAL, VK_IMAGE_LAYOUT_GENERAL, c->family, VK_QUEUE_FAMILY_EXTERNAL);
    c->frame = *next;
    c->dirty = 1;
    c->first = 0;
    return 1;
}

/* ---- The display (async-camera.cpp's draw; display thread) ---- */

static int x11_button(int button) { return button == 2 ? 1 << 10 : button == 4 ? 1 << 9 : button == 1 ? 1 << 8 : 0; }

typedef struct { int known, focused, inside, mask, x, y, width, height; } Pointer;

static Pointer poll_pointer(Camera *c, int wantPosition)
{
    Pointer p = { 0 };
    Xcb *x = &c->xcb;
    if (!x->connection || x->has_error(x->connection)) return p;
    void *error = NULL;
    XcbFocusReply *focus = x->get_input_focus_reply(x->connection, x->get_input_focus(x->connection), &error);
    free(error);
    error = NULL;
    /* PointerRoot (1): the focus follows the pointer (no window manager, as on Xvfb). */
    XcbPointerReply *pointer = x->query_pointer_reply(x->connection, x->query_pointer(x->connection, x->window), &error);
    free(error);
    error = NULL;
    if (!focus || !pointer) { free(focus); free(pointer); return p; }
    p.known = 1;
    p.focused = focus->focus == x->window || focus->focus == 1;
    p.mask = pointer->mask;
    p.x = pointer->win_x;
    p.y = pointer->win_y;
    free(focus);
    free(pointer);
    if (wantPosition) {
        XcbGeometryReply *g = x->get_geometry_reply(x->connection, x->get_geometry(x->connection, x->window), &error);
        free(error);
        if (g) {
            p.width = g->width;
            p.height = g->height;
            free(g);
        }
    }
    return p;
}

static void destroy_swapchain(Camera *c)
{
    for (uint32_t i = 0; i < c->imageCount; i++) {
        if (c->views[i]) c->vk.vkDestroyImageView(c->device, c->views[i], NULL);
        if (c->renderDone[i]) c->vk.vkDestroySemaphore(c->device, c->renderDone[i], NULL);
        c->views[i] = VK_NULL_HANDLE;
        c->renderDone[i] = VK_NULL_HANDLE;
    }
    c->imageCount = 0;
    if (c->swapchain) c->vk.vkDestroySwapchainKHR(c->device, c->swapchain, NULL);
    c->swapchain = VK_NULL_HANDLE;
}

static int make_display_pipeline(Camera *c, VkFormat format);

/* The window's swapchain at the surface's size (display thread, the queue idle); 0 extent:
 * minimized. FIFO, as the presenter's with vsync. */
static int make_swapchain(Camera *c, uint32_t width, uint32_t height)
{
    VkSurfaceCapabilitiesKHR caps;
    if (!OK(c->vk.vkGetPhysicalDeviceSurfaceCapabilitiesKHR(c->physical, c->surface, &caps))) return 0;
    VkExtent2D size = caps.currentExtent.width != 0xFFFFFFFFu ? caps.currentExtent : (VkExtent2D) { width, height };
    c->vk.vkQueueWaitIdle(c->queue);
    VkSwapchainKHR old = c->swapchain;
    c->swapchain = VK_NULL_HANDLE;
    for (uint32_t i = 0; i < c->imageCount; i++) {
        c->vk.vkDestroyImageView(c->device, c->views[i], NULL);
        c->vk.vkDestroySemaphore(c->device, c->renderDone[i], NULL);
        c->views[i] = VK_NULL_HANDLE;
        c->renderDone[i] = VK_NULL_HANDLE;
    }
    c->imageCount = 0;
    c->extent = size;
    if (!size.width || !size.height) {
        if (old) c->vk.vkDestroySwapchainKHR(c->device, old, NULL);
        return 1;
    }
    uint32_t count = 0;
    VkSurfaceFormatKHR formats[64];
    c->vk.vkGetPhysicalDeviceSurfaceFormatsKHR(c->physical, c->surface, &count, NULL);
    if (count > 64) count = 64;
    if (!count || c->vk.vkGetPhysicalDeviceSurfaceFormatsKHR(c->physical, c->surface, &count, formats) < 0) return 0;
    /* Gamma color space, the values as they are (VkPresenter.Recreate). */
    VkSurfaceFormatKHR chosen = formats[0];
    for (uint32_t i = 0; i < count; i++)
        if (formats[i].colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR &&
            (formats[i].format == VK_FORMAT_B8G8R8A8_UNORM || formats[i].format == VK_FORMAT_R8G8B8A8_UNORM)) { chosen = formats[i]; break; }
    uint32_t images = caps.minImageCount > 3 ? caps.minImageCount : 3;
    if (caps.maxImageCount && images > caps.maxImageCount) images = caps.maxImageCount;
    VkCompositeAlphaFlagBitsKHR composite = (caps.supportedCompositeAlpha & VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR) ? VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR
        : (VkCompositeAlphaFlagBitsKHR)(caps.supportedCompositeAlpha & -caps.supportedCompositeAlpha);
    VkSwapchainCreateInfoKHR info = { VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR, NULL, 0, c->surface, images, chosen.format,
        chosen.colorSpace, size, 1, VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT, VK_SHARING_MODE_EXCLUSIVE, 0, NULL,
        caps.currentTransform, composite, VK_PRESENT_MODE_FIFO_KHR, VK_TRUE, old };
    VkResult made = c->vk.vkCreateSwapchainKHR(c->device, &info, NULL, &c->swapchain);
    if (old) c->vk.vkDestroySwapchainKHR(c->device, old, NULL);
    if (!OK(made)) { c->swapchain = VK_NULL_HANDLE; return 0; }
    if (chosen.format != c->swapchainFormat && !make_display_pipeline(c, chosen.format)) return 0;
    c->swapchainFormat = chosen.format;
    count = MAX_IMAGES;
    if (c->vk.vkGetSwapchainImagesKHR(c->device, c->swapchain, &count, c->images) < 0) return 0;
    for (uint32_t i = 0; i < count; i++) {
        VkImageViewCreateInfo view = { VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO, NULL, 0, c->images[i], VK_IMAGE_VIEW_TYPE_2D, chosen.format,
            { 0 }, { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 } };
        VkSemaphoreCreateInfo semaphore = { VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO, NULL, 0 };
        if (!OK(c->vk.vkCreateImageView(c->device, &view, NULL, &c->views[i])) ||
            !OK(c->vk.vkCreateSemaphore(c->device, &semaphore, NULL, &c->renderDone[i]))) { c->imageCount = i + 1; return 0; }
    }
    c->imageCount = count;
    c->refreshCycle = 0;
    c->lastTimedAt = 0;
    return 1;
}

/* The display's times for past presents (VK_GOOGLE_display_timing): refreshes between two
 * consecutive moved pictures, for camera_motion's coverage. */
static void read_timing(Camera *c)
{
    if (!c->refreshCycle) {
        VkRefreshCycleDurationGOOGLE cycle = { 0 };
        if (!OK(c->vk.vkGetRefreshCycleDurationGOOGLE(c->device, c->swapchain, &cycle)) || !cycle.refreshDuration) { c->timing = 0; return; }
        c->refreshCycle = cycle.refreshDuration;
    }
    VkPastPresentationTimingGOOGLE past[8];
    uint32_t count = 8;
    if (c->vk.vkGetPastPresentationTimingGOOGLE(c->device, c->swapchain, &count, past) < 0) { c->timing = 0; return; }
    for (uint32_t i = 0; i < count; i++) {
        uint32_t id = past[i].presentID;
        if (id == c->lastTimedId + 1 && c->lastTimedAt && c->movedById[id % 64] && c->movedById[(id - 1) % 64] &&
            past[i].actualPresentTime > c->lastTimedAt) {
            uint64_t refreshes = (past[i].actualPresentTime - c->lastTimedAt + c->refreshCycle / 2) / c->refreshCycle;
            camera_motion_displayed(&c->motion, 1, refreshes ? (long long)refreshes : 1);
        }
        c->lastTimedId = id;
        c->lastTimedAt = past[i].actualPresentTime;
    }
}

/* Draws and presents the next picture (async-camera.cpp's draw). 0: presenting failed for good. */
static int draw(Camera *c)
{
    pthread_mutex_lock(&c->lock);
    if (c->first) { pthread_mutex_unlock(&c->lock); return 1; }
    double now = seconds();
    double period = camera_period_of(c->frame.hz, c->refreshCycle);
    double tick = camera_tick(now, c->lastDisplayTick, period);
    int windowed = c->xcb.connection != NULL;
    Pointer pointer = { 0 };
    int wantPointer = windowed && (c->frame.dragButton || c->frame.hasPointer || c->heldButton);
    if (wantPointer || windowed) pointer = poll_pointer(c, wantPointer);
    /* Without the window system's answer (Wayland, an X error) the window counts as focused and
     * the pointer as where the game frame left it. */
    int foreground = !pointer.known || pointer.focused;
    /* A held pan can outlive a managed frame. Losing the focus releases the keys: the game's
     * next frame eases out what they added. */
    if (!foreground && !c->frame.keysWithoutFocus) camera_law_release(&c->frame.path, now, camera_law_epsilon(c->frame.camera.size, c->frame.height));
    CameraPose next = camera_glided(&c->glide, camera_at(&c->frame.path, tick + period), tick + period);
    float aspect = camera_frame_aspect(&c->frame);
    int drag = pointer.known && foreground && c->frame.dragButton && (pointer.mask & x11_button(c->frame.dragButton));
    int cursor = pointer.known && foreground && (drag || c->frame.hasPointer) && pointer.width && pointer.height;
    int dx = 0, dy = 0;
    if (cursor && c->frame.hasPointer) {
        dx = (int)lroundf((float)pointer.x * c->frame.width / pointer.width - c->frame.mouseX);
        dy = (int)lroundf((float)pointer.y * c->frame.height / pointer.height - c->frame.mouseY);
    }
    if (drag && cursor) {
        float u = (float)pointer.x / pointer.width;
        float v = 1.f - (float)pointer.y / pointer.height - 1.f / (c->frame.renderHeight > 0 ? c->frame.renderHeight : c->frame.height);
        next = camera_dragged(&c->frame, u, v, next.size, aspect);
    }
    /* A game frame still carrying the old grip may arrive after the physical release. */
    if (drag) c->heldButton = c->frame.dragButton;
    if (c->heldButton && !drag) {
        if (pointer.known && foreground && !(pointer.mask & x11_button(c->heldButton))) next = c->current;
        else c->heldButton = 0;
    }
    /* `displayed` is the picture drawn last, even before its present: a pan button's grip read
     * from it (moono_camera_grip) is where the view is held from, and a picture drawn past it would
     * step back once the grip's steer came. */
    pthread_mutex_lock(&viewLock);
    next = camera_grip_hold(gripHolds, c->drawnFor, displayed.generation == c->frame.generation, c->drawn, next);
    c->drawn = next;
    c->drawnFor = tick + period;
    atomic_store_explicit(&c->drawnForShared, c->drawnFor, memory_order_relaxed);
    displayed = camera_shown(&c->frame, next);
    pthread_mutex_unlock(&viewLock);
    c->active = now < c->frame.path.start + c->frame.path.duration || (foreground && c->frame.hasPointer && pointer.known) || drag;
    if (!c->dirty && dx == c->pointerDeltaX && dy == c->pointerDeltaY && camera_same_pose(next, c->current)) {
        pthread_mutex_unlock(&c->lock);
        return 1;
    }
    int width = c->frame.width, height = c->frame.height;
    pthread_mutex_unlock(&c->lock);

    /* The swapchain is this thread's alone. A size that is not the game frame's waits for the
     * next handover (the presenter hands over at the window's size). */
    if (!c->swapchain || c->extent.width != (uint32_t)width || c->extent.height != (uint32_t)height) {
        /* Under the lock: making it waits for the queue, which the handover submits to. */
        pthread_mutex_lock(&c->lock);
        int made = make_swapchain(c, (uint32_t)width, (uint32_t)height);
        pthread_mutex_unlock(&c->lock);
        if (!made) return 0;
        if (!c->swapchain || c->extent.width != (uint32_t)width || c->extent.height != (uint32_t)height) return 1;
    }
    int s = c->slot;
    Recording *r = &c->draws[s];
    if (!wait_recording(c, r)) return 0;
    uint32_t index = 0;
    VkResult acquired = c->vk.vkAcquireNextImageKHR(c->device, c->swapchain, (uint64_t)(period * 1e9), c->acquired[s], VK_NULL_HANDLE, &index);
    if (acquired == VK_TIMEOUT || acquired == VK_NOT_READY) {
        pthread_mutex_lock(&c->lock);
        c->dirty = 1;
        c->active = 1;
        pthread_mutex_unlock(&c->lock);
        return 1;
    }
    if (acquired == VK_ERROR_OUT_OF_DATE_KHR) { c->extent.width = 0; return 1; }
    if (acquired < 0) return 0;
    c->slot = (s + 1) % SLOTS;

    pthread_mutex_lock(&c->lock);
    /* The handover may have changed the frame meanwhile: draw for the pose computed above unless
     * it moved to a new size, then show it at the next tick. */
    int ok = begin_recording(c, r);
    if (ok) {
        VkCommandBuffer cb = r->cb;
        CameraPose photos[3];
        const Image *photoImages[3];
        const Image *candidates[4] = { &c->detail[0], &c->detail[1], &c->guardImage, &c->leadImage };
        const CameraPose poses[4] = { c->detailPose[0], c->detailPose[1], c->guard, c->lead };
        for (int i = 0; i < 3; i++) {
            int which = c->photos.order[i];
            photos[i] = candidates[which]->view ? poses[which] : (CameraPose) { 0 };
            photoImages[i] = candidates[which];
        }
        CameraConstants cb40;
        camera_display_constants(&c->frame, next, dx, dy, photos, atlas(c, &c->frame)->view != VK_NULL_HANDLE, c->cachedSky,
            c->warning.view != VK_NULL_HANDLE, cb40);
        /* The cache's world pixels from the screen's; the seam 45 pixels wide at 1080 lines. */
        cb40[40] = (next.x - next.size * aspect) * c->cacheDensity;
        cb40[41] = -(next.y + next.size) * c->cacheDensity;
        cb40[42] = 2 * next.size * aspect / c->frame.width * c->cacheDensity;
        cb40[43] = 2 * next.size / c->frame.height * c->cacheDensity;
        cb40[44] = (float)c->cacheW;
        cb40[45] = (float)c->cacheH;
        cb40[46] = (float)c->cacheEpoch;
        cb40[47] = 45.f * c->frame.height / 1080;
        const Image *bound[8] = { &c->texture, atlas(c, &c->frame), photoImages[0], photoImages[1], &c->foreground, NULL, &c->warning, photoImages[2] };
        Image target = { c->images[index], VK_NULL_HANDLE, c->views[index], c->extent.width, c->extent.height };
        transition(c, cb, target.image, VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, VK_QUEUE_FAMILY_IGNORED, VK_QUEUE_FAMILY_IGNORED);
        ok = draw_pass(c, r, c->display, target.view, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, 0, 0, (float)width, (float)height, bound, cb40);
        if (ok) {
            transition(c, cb, target.image, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, VK_QUEUE_FAMILY_IGNORED, VK_QUEUE_FAMILY_IGNORED);
            ok = OK(c->vk.vkEndCommandBuffer(cb));
        }
        if (ok) {
            VkPipelineStageFlags stage = VK_PIPELINE_STAGE_ALL_COMMANDS_BIT;
            VkSubmitInfo submit = { VK_STRUCTURE_TYPE_SUBMIT_INFO, NULL, 1, &c->acquired[s], &stage, 1, &cb, 1, &c->renderDone[index] };
            ok = OK(c->vk.vkQueueSubmit(c->queue, 1, &submit, r->fence));
            r->submitted = ok;
        }
        if (ok) {
            int moved = camera_motion_moved(c->current.x, c->current.y, c->current.size, next.x, next.y, next.size, c->frame.height);
            VkPresentTimeGOOGLE when = { ++c->presentId, 0 };
            VkPresentTimesInfoGOOGLE times = { VK_STRUCTURE_TYPE_PRESENT_TIMES_INFO_GOOGLE, NULL, 1, &when };
            c->movedById[c->presentId % 64] = (uint8_t)moved;
            VkPresentInfoKHR present = { VK_STRUCTURE_TYPE_PRESENT_INFO_KHR, c->timing ? &times : NULL, 1, &c->renderDone[index], 1, &c->swapchain, &index, NULL };
            VkResult presented = c->vk.vkQueuePresentKHR(c->queue, &present);
            if (presented == VK_ERROR_OUT_OF_DATE_KHR || presented == VK_SUBOPTIMAL_KHR) c->extent.width = 0;
            else if (presented < 0) ok = 0;
            if (presented >= 0 || presented == VK_ERROR_OUT_OF_DATE_KHR) {
                camera_count_present(&c->counters, moved);
                camera_motion_picture(&c->motion, seconds(), moved, period);
                camera_motion_path(&c->motion, moved, tick + period, next.x, next.y, next.size, c->frame.height);
                if (c->timing) read_timing(c);
                c->lastDisplayTick = tick;
                c->pointerDeltaX = dx;
                c->pointerDeltaY = dy;
                c->dirty = 0;
                c->current = next;
            }
        }
    }
    pthread_mutex_unlock(&c->lock);
    return ok;
}

static void sleep_until(double due)
{
    struct timespec t = { (time_t)due, (long)((due - (time_t)due) * 1e9) };
    while (clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &t, NULL) == EINTR) { }
}

static void *run(void *arg)
{
    Camera *c = arg;
    pthread_setname_np(pthread_self(), "Moono camera");
    double due = 0;
    for (;;) {
        pthread_mutex_lock(&c->lock);
        if (!c->active) {
            while (!c->woken && !c->stopping) pthread_cond_wait(&c->wake, &c->lock);
            due = 0;
        }
        c->woken = 0;
        int stop = c->stopping, hz = c->frame.hz;
        pthread_mutex_unlock(&c->lock);
        if (stop) break;
        if (due > seconds()) sleep_until(due);
        if (!draw(c)) { fail(c); break; }
        double period = camera_period_of(hz, c->refreshCycle), now = seconds();
        if (due == 0 || now - due > period * 4) due = now;
        due += period;
        if (due < now - period) due = now;
    }
    return NULL;
}

/* ---- Setup ---- */

static VkShaderModule module(Camera *c, const uint32_t *code, size_t size)
{
    VkShaderModuleCreateInfo info = { VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO, NULL, 0, size, code };
    VkShaderModule m = VK_NULL_HANDLE;
    c->vk.vkCreateShaderModule(c->device, &info, NULL, &m);
    return m;
}

static VkPipeline pipeline_to(Camera *c, VkShaderModule fragment, const VkFormat *formats, uint32_t count)
{
    VkPipelineShaderStageCreateInfo stages[2] = {
        { VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO, NULL, 0, VK_SHADER_STAGE_VERTEX_BIT, c->vertex, "main", NULL },
        { VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO, NULL, 0, VK_SHADER_STAGE_FRAGMENT_BIT, fragment, "main", NULL },
    };
    VkPipelineVertexInputStateCreateInfo input = { VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO };
    VkPipelineInputAssemblyStateCreateInfo assembly = { VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO, NULL, 0, VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST, 0 };
    VkPipelineViewportStateCreateInfo viewport = { VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO, NULL, 0, 1, NULL, 1, NULL };
    VkPipelineRasterizationStateCreateInfo raster = { VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO };
    raster.polygonMode = VK_POLYGON_MODE_FILL;
    raster.cullMode = VK_CULL_MODE_NONE;
    raster.lineWidth = 1;
    VkPipelineMultisampleStateCreateInfo multisample = { VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO };
    multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
    VkPipelineColorBlendAttachmentState attachments[2] = { { 0 }, { 0 } };
    attachments[0].colorWriteMask = attachments[1].colorWriteMask = 0xF;
    VkPipelineColorBlendStateCreateInfo blend = { VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO };
    blend.attachmentCount = count;
    blend.pAttachments = attachments;
    VkDynamicState states[2] = { VK_DYNAMIC_STATE_VIEWPORT, VK_DYNAMIC_STATE_SCISSOR };
    VkPipelineDynamicStateCreateInfo dynamic = { VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO, NULL, 0, 2, states };
    VkPipelineRenderingCreateInfo rendering = { VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO, NULL, 0, count, formats, VK_FORMAT_UNDEFINED, VK_FORMAT_UNDEFINED };
    VkGraphicsPipelineCreateInfo info = { VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO, &rendering, 0, 2, stages, &input, &assembly, NULL,
        &viewport, &raster, &multisample, NULL, &blend, &dynamic, c->layout, VK_NULL_HANDLE, 0, VK_NULL_HANDLE, -1 };
    VkPipeline p = VK_NULL_HANDLE;
    c->vk.vkCreateGraphicsPipelines(c->device, VK_NULL_HANDLE, 1, &info, NULL, &p);
    return p;
}

static VkPipeline pipeline(Camera *c, VkShaderModule fragment, VkFormat format)
{
    return pipeline_to(c, fragment, &format, 1);
}

static int make_display_pipeline(Camera *c, VkFormat format)
{
    if (c->display) c->vk.vkDestroyPipeline(c->device, c->display, NULL);
    c->display = pipeline(c, c->pixelModule, format);
    return c->display != VK_NULL_HANDLE;
}

static int make_recording(Camera *c, Recording *r)
{
    VkCommandBufferAllocateInfo alloc = { VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO, NULL, c->pool, VK_COMMAND_BUFFER_LEVEL_PRIMARY, 1 };
    VkFenceCreateInfo fence = { VK_STRUCTURE_TYPE_FENCE_CREATE_INFO, NULL, 0 };
    VkDescriptorPoolSize size = { VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 10 * SETS_PER_POOL };
    VkDescriptorPoolCreateInfo pool = { VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO, NULL, 0, SETS_PER_POOL, 1, &size };
    return OK(c->vk.vkAllocateCommandBuffers(c->device, &alloc, &r->cb)) && OK(c->vk.vkCreateFence(c->device, &fence, NULL, &r->fence)) &&
        OK(c->vk.vkCreateDescriptorPool(c->device, &pool, NULL, &r->pool));
}

static int load_xcb(Camera *c, uint64_t window)
{
    Xcb *x = &c->xcb;
    if (!window || !(x->library = dlopen("libxcb.so.1", RTLD_NOW | RTLD_LOCAL))) return 0;
#define XCB(name) if (!(*(void **)&x->name = dlsym(x->library, "xcb_" #name))) return 0;
    XCB(connect) XCB(disconnect) XCB(query_pointer) XCB(query_pointer_reply) XCB(get_input_focus) XCB(get_input_focus_reply)
    XCB(get_geometry) XCB(get_geometry_reply)
#undef XCB
    if (!(*(void **)&x->has_error = dlsym(x->library, "xcb_connection_has_error"))) return 0;
    x->connection = x->connect(NULL, NULL);
    if (!x->connection || x->has_error(x->connection)) {
        if (x->connection) x->disconnect(x->connection);
        x->connection = NULL;
        return 0;
    }
    x->window = (uint32_t)window;
    return 1;
}

static void destroy(Camera *c)
{
    if (c->device) {
        Vk *v = &c->vk;
        v->vkDeviceWaitIdle(c->device);
        destroy_swapchain(c);
        Image *images[] = { &c->shared, &c->dummy, &c->texture, &c->foreground, &c->key, &c->cleanForeground, &c->guardImage, &c->leadImage, &c->warning,
            &c->terrainAtlas, &c->detail[0], &c->detail[1], &c->captured[0].image, &c->captured[1].image, &c->pendingTerrain.image, &c->pendingWarning.image,
            &c->dummyStamp, &c->cacheImage, &c->cacheStamp };
        for (size_t i = 0; i < sizeof images / sizeof *images; i++) destroy_image(c, images[i]);
        free_buffer(c, &c->pendingTerrain.staging, &c->pendingTerrain.stagingMemory);
        free_buffer(c, &c->pendingWarning.staging, &c->pendingWarning.stagingMemory);
        for (int i = 0; i < 4; i++) free_buffer(c, &c->retiredBuffers[i], &c->retiredMemory[i]);
        Recording *recordings[] = { &c->handover, &c->draws[0], &c->draws[1] };
        for (int i = 0; i < 3; i++) {
            if (recordings[i]->fence) v->vkDestroyFence(c->device, recordings[i]->fence, NULL);
            if (recordings[i]->pool) v->vkDestroyDescriptorPool(c->device, recordings[i]->pool, NULL);
        }
        for (int i = 0; i < SLOTS; i++) if (c->acquired[i]) v->vkDestroySemaphore(c->device, c->acquired[i], NULL);
        VkPipeline pipelines[] = { c->calibrate, c->separate, c->history, c->guardPipeline, c->atlasPipeline, c->display, c->storePipeline };
        for (size_t i = 0; i < 7; i++) if (pipelines[i]) v->vkDestroyPipeline(c->device, pipelines[i], NULL);
        VkShaderModule modules[] = { c->vertex, c->calibrateModule, c->separateModule, c->historyModule, c->guardModule, c->atlasModule, c->pixelModule, c->storeModule };
        for (size_t i = 0; i < 8; i++) if (modules[i]) v->vkDestroyShaderModule(c->device, modules[i], NULL);
        if (c->layout) v->vkDestroyPipelineLayout(c->device, c->layout, NULL);
        if (c->setLayout) v->vkDestroyDescriptorSetLayout(c->device, c->setLayout, NULL);
        if (c->sampler) v->vkDestroySampler(c->device, c->sampler, NULL);
        if (c->repeatSampler) v->vkDestroySampler(c->device, c->repeatSampler, NULL);
        if (c->nearestSampler) v->vkDestroySampler(c->device, c->nearestSampler, NULL);
        if (c->pool) v->vkDestroyCommandPool(c->device, c->pool, NULL);
        v->vkDestroyDevice(c->device, NULL);
    }
    if (c->xcb.connection) c->xcb.disconnect(c->xcb.connection);
    if (c->xcb.library) dlclose(c->xcb.library);
    pthread_mutex_destroy(&c->lock);
    pthread_cond_destroy(&c->wake);
    free(c);
}

static int has_extension(Camera *c, const char *name)
{
    uint32_t count = 0;
    c->vk.vkEnumerateDeviceExtensionProperties(c->physical, NULL, &count, NULL);
    VkExtensionProperties *list = calloc(count ? count : 1, sizeof *list);
    int found = 0;
    if (list && c->vk.vkEnumerateDeviceExtensionProperties(c->physical, NULL, &count, list) >= 0)
        for (uint32_t i = 0; i < count && !found; i++) found = !strcmp(list[i].extensionName, name);
    free(list);
    return found;
}

/* Why moono_camera_start returned NULL (moono_camera_why). */
static char why[160];

static int init(Camera *c, const CameraStartInfo *info)
{
    void *loader = dlopen("libvulkan.so.1", RTLD_NOW | RTLD_LOCAL | RTLD_NOLOAD);
    if (!loader) loader = dlopen("libvulkan.so.1", RTLD_NOW | RTLD_LOCAL);
    PFN_vkGetInstanceProcAddr gipa = loader ? (PFN_vkGetInstanceProcAddr)dlsym(loader, "vkGetInstanceProcAddr") : NULL;
    if (!gipa) { snprintf(why, sizeof why, "no Vulkan loader"); return 0; }
    c->instance = (VkInstance)info->instance;
    c->physical = (VkPhysicalDevice)info->physical;
    c->surface = (VkSurfaceKHR)info->surface;
    c->family = (uint32_t)info->queueFamily;
#define LOAD_INSTANCE(name) if (!(c->vk.name = (PFN_##name)gipa(c->instance, #name))) { snprintf(why, sizeof why, "no %s", #name); return 0; }
    VK_INSTANCE_FUNCTIONS(LOAD_INSTANCE)
#undef LOAD_INSTANCE
    VkBool32 present = VK_FALSE;
    c->vk.vkGetPhysicalDeviceSurfaceSupportKHR(c->physical, c->family, c->surface, &present);
    if (!present) { snprintf(why, sizeof why, "the queue family cannot present to the window"); return 0; }
    if (!has_extension(c, "VK_KHR_external_memory_fd")) { snprintf(why, sizeof why, "the device has no VK_KHR_external_memory_fd"); return 0; }
    VkPhysicalDeviceProperties props;
    c->vk.vkGetPhysicalDeviceProperties(c->physical, &props);
    if (props.limits.maxPushConstantsSize < sizeof(CameraConstants)) { snprintf(why, sizeof why, "push constants of %u bytes", props.limits.maxPushConstantsSize); return 0; }
    c->vk.vkGetPhysicalDeviceMemoryProperties(c->physical, &c->memory);
    VkPhysicalDeviceVulkan13Features f13 = { VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES };
    f13.dynamicRendering = VK_TRUE;
    float priority = 1;
    VkDeviceQueueCreateInfo queue = { VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, NULL, 0, c->family, 1, &priority };
    c->timing = has_extension(c, "VK_GOOGLE_display_timing");
    const char *extensions[] = { "VK_KHR_swapchain", "VK_KHR_external_memory_fd", "VK_GOOGLE_display_timing" };
    VkDeviceCreateInfo device = { VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, &f13, 0, 1, &queue, 0, NULL, c->timing ? 3 : 2, extensions, NULL };
    VkResult made = c->vk.vkCreateDevice(c->physical, &device, NULL, &c->device);
    if (!OK(made)) { snprintf(why, sizeof why, "vkCreateDevice failed (%d)", (int)made); c->device = VK_NULL_HANDLE; return 0; }
#define LOAD_DEVICE(name) if (!(c->vk.name = (PFN_##name)c->vk.vkGetDeviceProcAddr(c->device, #name))) { snprintf(why, sizeof why, "no %s", #name); return 0; }
    VK_DEVICE_FUNCTIONS(LOAD_DEVICE)
    if (c->timing) { VK_TIMING_FUNCTIONS(LOAD_DEVICE) }
#undef LOAD_DEVICE
    c->vk.vkGetDeviceQueue(c->device, c->family, 0, &c->queue);
    VkCommandPoolCreateInfo pool = { VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO, NULL, VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT, c->family };
    VkSamplerCreateInfo sampler = { VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO, NULL, 0, VK_FILTER_LINEAR, VK_FILTER_LINEAR, VK_SAMPLER_MIPMAP_MODE_NEAREST,
        VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE, VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE, VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE, 0, VK_FALSE, 1,
        VK_FALSE, VK_COMPARE_OP_NEVER, 0, VK_LOD_CLAMP_NONE, VK_BORDER_COLOR_FLOAT_TRANSPARENT_BLACK, VK_FALSE };
    VkSamplerCreateInfo repeat = sampler;
    repeat.addressModeU = repeat.addressModeV = VK_SAMPLER_ADDRESS_MODE_REPEAT;
    VkSamplerCreateInfo nearest = sampler;
    nearest.magFilter = nearest.minFilter = VK_FILTER_NEAREST;
    VkDescriptorSetLayoutBinding bindings[10];
    for (uint32_t i = 0; i < 10; i++)
        bindings[i] = (VkDescriptorSetLayoutBinding) { i, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1, VK_SHADER_STAGE_FRAGMENT_BIT, NULL };
    VkDescriptorSetLayoutCreateInfo set = { VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO, NULL, 0, 10, bindings };
    VkPushConstantRange range = { VK_SHADER_STAGE_FRAGMENT_BIT, 0, sizeof(CameraConstants) };
    if (!OK(c->vk.vkCreateCommandPool(c->device, &pool, NULL, &c->pool)) || !OK(c->vk.vkCreateSampler(c->device, &sampler, NULL, &c->sampler)) ||
        !OK(c->vk.vkCreateSampler(c->device, &repeat, NULL, &c->repeatSampler)) ||
        !OK(c->vk.vkCreateSampler(c->device, &nearest, NULL, &c->nearestSampler)) ||
        !OK(c->vk.vkCreateDescriptorSetLayout(c->device, &set, NULL, &c->setLayout))) { snprintf(why, sizeof why, "the device's objects"); return 0; }
    VkPipelineLayoutCreateInfo layout = { VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO, NULL, 0, 1, &c->setLayout, 1, &range };
    if (!OK(c->vk.vkCreatePipelineLayout(c->device, &layout, NULL, &c->layout))) { snprintf(why, sizeof why, "the pipeline layout"); return 0; }
    c->vertex = module(c, cameraVertex, sizeof cameraVertex);
    c->calibrateModule = module(c, cameraCalibrate, sizeof cameraCalibrate);
    c->separateModule = module(c, cameraSeparate, sizeof cameraSeparate);
    c->historyModule = module(c, cameraHistory, sizeof cameraHistory);
    c->guardModule = module(c, cameraGuard, sizeof cameraGuard);
    c->atlasModule = module(c, cameraAtlas, sizeof cameraAtlas);
    c->pixelModule = module(c, cameraPixel, sizeof cameraPixel);
    c->storeModule = module(c, cameraStore, sizeof cameraStore);
    VkFormat cacheFormats[2] = { FORMAT, VK_FORMAT_R16_UINT };
    if (!c->vertex || !c->calibrateModule || !c->separateModule || !c->historyModule || !c->guardModule || !c->atlasModule || !c->pixelModule ||
        !c->storeModule || !(c->storePipeline = pipeline_to(c, c->storeModule, cacheFormats, 2)) ||
        !(c->calibrate = pipeline(c, c->calibrateModule, FORMAT)) || !(c->separate = pipeline(c, c->separateModule, FORMAT)) ||
        !(c->history = pipeline(c, c->historyModule, FORMAT)) || !(c->guardPipeline = pipeline(c, c->guardModule, FORMAT)) ||
        !(c->atlasPipeline = pipeline(c, c->atlasModule, FORMAT))) { snprintf(why, sizeof why, "the shaders"); return 0; }
    if (!make_recording(c, &c->handover) || !make_recording(c, &c->draws[0]) || !make_recording(c, &c->draws[1])) { snprintf(why, sizeof why, "command buffers"); return 0; }
    VkSemaphoreCreateInfo semaphore = { VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO, NULL, 0 };
    for (int i = 0; i < SLOTS; i++)
        if (!OK(c->vk.vkCreateSemaphore(c->device, &semaphore, NULL, &c->acquired[i]))) { snprintf(why, sizeof why, "semaphores"); return 0; }
    /* The 1x1 picture bound where async-camera.cpp binds none. */
    if (!begin_recording(c, &c->handover) || !make_image(c, c->handover.cb, &c->dummy, 1, 1, 0) ||
        !make_image_format(c, c->handover.cb, &c->dummyStamp, 1, 1, 0, VK_FORMAT_R16_UINT)) { snprintf(why, sizeof why, "an image"); return 0; }
    VkClearColorValue none = { { 0 } };
    VkImageSubresourceRange whole = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
    c->vk.vkCmdClearColorImage(c->handover.cb, c->dummy.image, VK_IMAGE_LAYOUT_GENERAL, &none, 1, &whole);
    c->vk.vkCmdClearColorImage(c->handover.cb, c->dummyStamp.image, VK_IMAGE_LAYOUT_GENERAL, &none, 1, &whole);
    VkSubmitInfo submit = { VK_STRUCTURE_TYPE_SUBMIT_INFO, NULL, 0, NULL, NULL, 1, &c->handover.cb, 0, NULL };
    if (!OK(c->vk.vkEndCommandBuffer(c->handover.cb)) || !OK(c->vk.vkQueueSubmit(c->queue, 1, &submit, c->handover.fence))) { snprintf(why, sizeof why, "the first submission"); return 0; }
    c->handover.submitted = 1;
    load_xcb(c, info->x11Window);
    return 1;
}

/* ---- Exports (VkNativeCamera.cs; the presenter thread, in native code) ---- */

EXPORT Camera *moono_camera_start(const CameraStartInfo *info)
{
    why[0] = 0;
    if (!info || info->size != (int)sizeof *info || info->frameSize != (int)sizeof(CameraFrame) || info->viewSize != (int)sizeof(CameraView)) {
        snprintf(why, sizeof why, "the structures' sizes differ from the player's");
        return NULL;
    }
    Camera *c = calloc(1, sizeof *c);
    if (!c) return NULL;
    pthread_mutex_init(&c->lock, NULL);
    pthread_cond_init(&c->wake, NULL);
    c->first = 1;
    c->frame.generation = -1;
    c->photos.order[0] = 0;
    c->photos.order[1] = 1;
    c->photos.order[2] = CAMERA_GUARD_SLOT;
    c->photos.order[3] = CAMERA_LEAD_SLOT;
    if (!init(c, info)) { destroy(c); return NULL; }
    if (pthread_create(&c->thread, NULL, run, c)) { snprintf(why, sizeof why, "no thread"); destroy(c); return NULL; }
    c->threadStarted = 1;
    return c;
}

EXPORT const char *moono_camera_why(void) { return why; }

/* The window system the pointer comes from: 1 X11, 0 none. */
EXPORT int moono_camera_pointer(Camera *c) { return c->xcb.connection != NULL; }

/* The handover image at least `width` x `height` (`out->fd` -1: as it was). */
EXPORT int moono_camera_target(Camera *c, int width, int height, CameraTarget *out)
{
    pthread_mutex_lock(&c->lock);
    int ok = !atomic_load(&c->failed);
    out->fd = -1;
    if (ok && ((int)c->shared.width < width || (int)c->shared.height < height)) {
        ok = wait_recording(c, &c->handover);
        uint32_t w = (uint32_t)width > c->shared.width ? (uint32_t)width : c->shared.width;
        uint32_t h = (uint32_t)height > c->shared.height ? (uint32_t)height : c->shared.height;
        if (ok) ok = begin_recording(c, &c->handover) && make_image(c, c->handover.cb, &c->shared, w, h, 1);
        if (ok) {
            /* Given to the presenter's device: EXTERNAL owns it in GENERAL between handovers. */
            transition(c, c->handover.cb, c->shared.image, VK_IMAGE_LAYOUT_GENERAL, VK_IMAGE_LAYOUT_GENERAL, c->family, VK_QUEUE_FAMILY_EXTERNAL);
            VkSubmitInfo submit = { VK_STRUCTURE_TYPE_SUBMIT_INFO, NULL, 0, NULL, NULL, 1, &c->handover.cb, 0, NULL };
            ok = OK(c->vk.vkEndCommandBuffer(c->handover.cb)) && OK(c->vk.vkQueueSubmit(c->queue, 1, &submit, c->handover.fence));
            c->handover.submitted = ok;
            ok = ok && wait_recording(c, &c->handover);
        }
        VkMemoryGetFdInfoKHR get = { VK_STRUCTURE_TYPE_MEMORY_GET_FD_INFO_KHR, NULL, c->shared.memory, VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT };
        if (ok) ok = OK(c->vk.vkGetMemoryFdKHR(c->device, &get, &out->fd));
        if (ok) c->sharedSerial++;
        else fail(c);
    }
    out->width = (int)c->shared.width;
    out->height = (int)c->shared.height;
    out->memoryType = c->sharedType;
    out->allocationSize = c->sharedSize;
    out->serial = c->sharedSerial;
    pthread_mutex_unlock(&c->lock);
    return ok;
}

/* Before the presenter's submission writes the handover image: the last handover's reads are
 * done. 0: the camera failed (the presenter stops it). */
EXPORT int moono_camera_acquire(Camera *c)
{
    pthread_mutex_lock(&c->lock);
    int ok = !atomic_load(&c->failed) && wait_recording(c, &c->handover);
    pthread_mutex_unlock(&c->lock);
    return ok;
}

/* After the presenter's submission that wrote the handover image completed (moono_camera_handover,
 * with raw input's steer). */
static int hand_over(Camera *c, const CameraFrame *f)
{
    pthread_mutex_lock(&c->lock);
    c->handovers++;
    camera_count_handover(&c->counters, seconds());
    int ok = !atomic_load(&c->failed) && c->shared.image && begin_recording(c, &c->handover);
    /* The last handover's uploads are done (its fence): their staging buffers can go. */
    for (int i = 0; ok && i < 4; i++) free_buffer(c, &c->retiredBuffers[i], &c->retiredMemory[i]);
    ok = ok && publish(c, f);
    if (ok) ok = OK(c->vk.vkEndCommandBuffer(c->handover.cb));
    if (ok) {
        VkSubmitInfo submit = { VK_STRUCTURE_TYPE_SUBMIT_INFO, NULL, 0, NULL, NULL, 1, &c->handover.cb, 0, NULL };
        ok = OK(c->vk.vkQueueSubmit(c->queue, 1, &submit, c->handover.fence));
        c->handover.submitted = ok;
    }
    if (!ok) fail(c);
    c->woken = 1;
    pthread_cond_signal(&c->wake);
    pthread_mutex_unlock(&c->lock);
    return ok;
}

/* The sandbox's launcher: `steered`'s trajectory for the frame handed over last (`handovers` of
 * them so far, else nothing changes), moved by a pan key or the wheel at `eventTime` (0: not timed). */
EXPORT int moono_camera_steer(Camera *c, unsigned handovers, const CameraFrame *steered, double eventTime)
{
    pthread_mutex_lock(&c->lock);
    int ok = !c->first && c->handovers == handovers;
    if (ok) {
        c->frame.path = steered->path;
        c->frame.keysWithoutFocus = steered->keysWithoutFocus;
        /* A pan button the frame did not take: its grip, and a release's end of the hold. */
        CameraGlide kept = c->glide;
        int glide = camera_glide_tracks_path(&c->glide, c->frame.dragButton, steered->dragButton);
        if (glide == CAMERA_HANDOVER_GRIP) camera_glide_grip_zoom(&c->glide, kept, c->drawn, c->drawnFor, c->frame.height, &c->frame.path);
        c->frame.dragButton = steered->dragButton;
        c->frame.anchorX = steered->anchorX;
        c->frame.anchorY = steered->anchorY;
        if (c->frame.releaseSequence != steered->releaseSequence) c->heldButton = 0;
        c->frame.releaseSequence = steered->releaseSequence;
        /* The picture drawn last can be past where the steered trajectory has the view then: ease from it. */
        if (glide && c->drawnFor > 0) {
            CameraPose is = camera_at(&c->frame.path, c->drawnFor);
            double pixels = camera_pose_gap(c->drawn, is, c->frame.height);
            camera_glide_steer(&c->glide, c->drawn, c->drawnFor, pixels, &c->frame.path);
        }
        camera_motion_steer(&c->motion, eventTime, c->counters.lastHandover);
        c->dirty = 1;
        c->active = 1;
        c->woken = 1;
        pthread_cond_signal(&c->wake);
    }
    pthread_mutex_unlock(&c->lock);
    return ok;
}

EXPORT int moono_camera_warning(Camera *c, const uint8_t *pixels, uint32_t width, uint32_t height)
{
    pthread_mutex_lock(&c->lock);
    int ok = c->warning.view || c->pendingWarning.pending ? 1 : pixels && width && height && stage_upload(c, &c->pendingWarning, pixels, width, height);
    pthread_mutex_unlock(&c->lock);
    return ok;
}

/* The colony's photograph, installed at the next handover without an overlay. */
EXPORT int moono_camera_background(Camera *c, const uint8_t *pixels, uint32_t width, uint32_t height)
{
    pthread_mutex_lock(&c->lock);
    Upload *u = &c->pendingTerrain;
    int ok = pixels && width && height && stage_upload(c, u, pixels, width, height);
    if (!ok) {
        /* No photograph yet, or an upload failed. Supersede even an unconsumed
         * upload, but keep the outgoing frame's picture until publish. */
        free_buffer(c, &u->staging, &u->stagingMemory);
        u->pending = 1;
        ok = !pixels && !width && !height;
    }
    pthread_mutex_unlock(&c->lock);
    return ok;
}

static void input_detach(Camera *c);

EXPORT void moono_camera_stop(Camera *c)
{
    if (!c) return;
    input_detach(c);
    if (c->threadStarted) {
        pthread_mutex_lock(&c->lock);
        c->stopping = 1;
        pthread_cond_signal(&c->wake);
        pthread_mutex_unlock(&c->lock);
        pthread_join(c->thread, NULL);
    }
    destroy(c);
    pthread_mutex_lock(&viewLock);
    displayed.generation = -1;
    pthread_mutex_unlock(&viewLock);
}

/* 0: running; 1: failed (the presenter stops it and goes back to its own swapchain). */
EXPORT int moono_camera_failed(Camera *c) { return atomic_load(&c->failed); }

EXPORT void moono_camera_stats(Camera *c, CameraStats *out)
{
    pthread_mutex_lock(&c->lock);
    *out = camera_take_stats(&c->counters);
    pthread_mutex_unlock(&c->lock);
}

/* Smoothness while moving since the last call (async_camera_metrics.h). */
EXPORT void moono_camera_motion(Camera *c, CameraMotionReport *out)
{
    pthread_mutex_lock(&c->lock);
    camera_motion_take(&c->motion, seconds(), out);
    pthread_mutex_unlock(&c->lock);
}

/* 1 when the refresh counts come from the display (VK_GOOGLE_display_timing). */
EXPORT int moono_camera_display_timed(Camera *c) { return c->timing; }

/* The refresh the last picture was drawn for (0: none yet): a pan key's up in the sandbox's
 * launcher keeps its drive through the step that picture showed (CameraSteer.Key). */
EXPORT double moono_camera_drawn_for(Camera *c) { return atomic_load_explicit(&c->drawnForShared, memory_order_relaxed); }

EXPORT void moono_camera_read(CameraView *out)
{
    pthread_mutex_lock(&viewLock);
    *out = displayed;
    pthread_mutex_unlock(&viewLock);
}

/* A pan button going down (the sandbox's launcher, raw input): `hold` 1 reads the view shown into
 * `out`, which grips there, and holds every picture drawn from then on at it, so none moves past
 * the grip before its steer is in; `hold` 0, once the steer is in or refused, lets the view go on
 * (async-camera.cpp's camera_grip). */
EXPORT void moono_camera_grip(int hold, CameraView *out)
{
    pthread_mutex_lock(&viewLock);
    if (hold) {
        gripHolds++;
        if (out) *out = displayed;
    } else if (gripHolds > 0)
        gripHolds--;
    pthread_mutex_unlock(&viewLock);
}

/* ---- Raw input outside the sandbox (async_camera_input.h; docs/tweaks/smooth-camera.md, "Raw
 * input outside the sandbox"): async-camera.cpp's, on X11. A thread of its own, on an X
 * connection of its own, takes the X Input Extension's raw key, button and motion events of the
 * master devices from the root window (XI 2.2) as they come, and steers the attached display
 * thread at once, never calling into .NET: a collection or a slow frame in the game does not hold
 * it. Raw events come whatever window has the focus, so it acts only while the game's window has
 * it (GetInputFocus, as poll_pointer reads it); when the window loses it (FocusOut, selected on
 * the game's window by this connection), the keys and buttons held go up, as GLFW lets the
 * game's go. Event selections are per client: the game's own events (GLFW's connection) stay as
 * they were, and nothing is grabbed. The requests go through libxcb's xcb_send_request, so
 * libxcb.so.1 is all it needs (libxcb-xinput is not on every system).
 * A raw key event's keycode is GLFW's X11 scancode. A raw button is the physical one: the core
 * pointer mapping makes it the window's. The wheel comes as buttons 4 and 5 (XTEST, older
 * drivers) or, from a device with a vertical scroll valuator (libinput's, XWayland's), as raw
 * motion on it: a turn for each increment, as the server's buttons 4 and 5 for the window.
 * X makes no raw events for its auto-repeat, so the window's repeats are not matched.
 * A native Wayland window has nothing of the kind: there the view moves from the game's frames. */

typedef struct { const char *name; int global_id; } XcbExtension;
typedef struct { size_t count; XcbExtension *ext; uint8_t opcode, isvoid; } XcbRequest;
typedef struct {
    uint8_t response_type, pad0;
    uint16_t sequence;
    uint32_t length;
    uint8_t present, major_opcode, first_event, first_error;
} XcbExtensionReply;

enum { XI_SELECT_EVENTS = 46, XI_QUERY_VERSION = 47, XI_QUERY_DEVICE = 48 };
enum { XI_DEVICE_CHANGED = 1, XI_HIERARCHY_CHANGED = 11, XI_RAW_KEY_PRESS = 13, XI_RAW_KEY_RELEASE = 14,
       XI_RAW_BUTTON_PRESS = 15, XI_RAW_BUTTON_RELEASE = 16, XI_RAW_MOTION = 17 };
enum { X_FOCUS_IN = 9, X_FOCUS_OUT = 10, X_MAPPING_NOTIFY = 34, X_GENERIC_EVENT = 35 };

/* A device's vertical scroll valuator (XIQueryDevice), for its raw motion's wheel turns. */
typedef struct {
    int known, axis, absolute, hasLast;
    double increment, last, turned;
} InputDevice;

static XcbExtension xinput = { "XInputExtension", 0 };

static struct {
    pthread_mutex_t lock;
    CameraInput state;
    Camera *attached;
    CameraFrame base;
    int baseReady;
    unsigned handovers;
    int glfwByScan[512], unityByScan[512];
    atomic_int started; /* 0 not yet, 1 running, -1 failed */
    /* Raw key, button and wheel events with the game's window focused since the start (whether
     * raw input is alive: CameraInput's check against the window's own presses), and without it
     * since the last report. */
    atomic_llong focused;
    long long background;
    char why[160];
    /* The input thread's. */
    int foreground;
    uint8_t buttonMap[256];
    int buttonMapLength;
    InputDevice devices[256];
    /* libxcb */
    void *library, *connection;
    void *(*connect)(const char *, int *);
    int (*has_error)(void *);
    int (*flush)(void *);
    const XcbExtensionReply *(*get_extension_data)(void *, XcbExtension *);
    unsigned (*send_request)(void *, int, struct iovec *, const XcbRequest *);
    void *(*wait_for_reply)(void *, unsigned, void **);
    void *(*request_check)(void *, XcbCookie);
    uint8_t *(*wait_for_event)(void *);
    XcbCookie (*change_window_attributes)(void *, uint32_t, uint32_t, const uint32_t *);
    XcbCookie (*get_input_focus)(void *);
    XcbFocusReply *(*get_input_focus_reply)(void *, XcbCookie, void **);
    XcbCookie (*query_pointer)(void *, uint32_t);
    XcbPointerReply *(*query_pointer_reply)(void *, XcbCookie, void **);
    XcbCookie (*get_geometry)(void *, uint32_t);
    XcbGeometryReply *(*get_geometry_reply)(void *, XcbCookie, void **);
    XcbCookie (*get_pointer_mapping)(void *);
    uint8_t *(*get_pointer_mapping_reply)(void *, XcbCookie, void **);
    uint32_t window, root;
    uint8_t opcode;
} input = { .lock = PTHREAD_MUTEX_INITIALIZER };

static uint16_t read16(const uint8_t *p) { uint16_t v; memcpy(&v, p, 2); return v; }
static uint32_t read32(const uint8_t *p) { uint32_t v; memcpy(&v, p, 4); return v; }
static double read_fixed(const uint8_t *p) { int32_t whole; memcpy(&whole, p, 4); return whole + read32(p + 4) / 4294967296.0; }

/* An XI request (`body`: its 4 header bytes, which libxcb fills, then the rest). */
static unsigned xi_request(uint8_t opcode, int hasReply, void *body, size_t size)
{
    static char padding[4];
    XcbRequest request = { 2, &xinput, opcode, (uint8_t)!hasReply };
    struct iovec parts[4];
    parts[2].iov_base = body;
    parts[2].iov_len = size;
    parts[3].iov_base = padding;
    parts[3].iov_len = -size & 3;
    return input.send_request(input.connection, 1 /* XCB_REQUEST_CHECKED */, parts + 2, &request);
}

static CameraFrame input_steered(const CameraFrame *f, int *changed)
{
    SteerFrame in = { .path = f->path, .generation = f->generation, .width = f->width, .height = f->height, .renderHeight = f->renderHeight, .dragButton = f->dragButton,
        .releaseSequence = f->releaseSequence, .anchorX = f->anchorX, .anchorY = f->anchorY,
        .keysWithoutFocus = f->keysWithoutFocus, .cameraKeys = f->cameraKeys, .inputSequence = f->inputSequence }, out;
    *changed = camera_steer_apply(&input.state.steer, &in, &out) != 0;
    CameraFrame g = *f;
    g.path = out.path;
    g.keysWithoutFocus = out.keysWithoutFocus;
    g.dragButton = out.dragButton;
    g.anchorX = out.anchorX;
    g.anchorY = out.anchorY;
    g.releaseSequence = out.releaseSequence;
    return g;
}

/* The attached thread's trajectory again from its last frame and the events it did not take
 * (`time`: the event's, for the latency count; 0 after a handover). Under input.lock. */
static void input_steer_attached(double time)
{
    if (!input.attached || !input.baseReady) return;
    int changed;
    CameraFrame f = input_steered(&input.base, &changed);
    if (!changed && time > 0) return;
    moono_camera_steer(input.attached, input.handovers, &f, time);
}

static SteerArea input_shown_view(void)
{
    pthread_mutex_lock(&viewLock);
    SteerArea a = { displayed.left, displayed.bottom, displayed.width, displayed.height, displayed.generation };
    pthread_mutex_unlock(&viewLock);
    return a;
}

/* Input thread: whether the game's window has the focus (PointerRoot: the focus follows the
 * pointer, as on Xvfb with no window manager). */
static int input_focused(void)
{
    void *error = NULL;
    XcbFocusReply *r = input.get_input_focus_reply(input.connection, input.get_input_focus(input.connection), &error);
    free(error);
    input.foreground = r && (r->focus == input.window || r->focus == 1);
    free(r);
    return input.foreground;
}

/* Input thread: the pointer in the game's window, for the wheel's anchor and a pan button's grip. */
static void input_pointer(void)
{
    void *e1 = NULL, *e2 = NULL;
    XcbCookie pc = input.query_pointer(input.connection, input.window), gc = input.get_geometry(input.connection, input.window);
    XcbPointerReply *p = input.query_pointer_reply(input.connection, pc, &e1);
    XcbGeometryReply *g = input.get_geometry_reply(input.connection, gc, &e2);
    free(e1);
    free(e2);
    if (p && g && p->same_screen && g->width && g->height) {
        pthread_mutex_lock(&input.lock);
        if (camera_steer_pointer(&input.state.steer, (double)p->win_x / g->width, (double)p->win_y / g->height)) input_steer_attached(0);
        pthread_mutex_unlock(&input.lock);
    }
    free(p);
    free(g);
}

/* Under input.lock: the keys and buttons held go up (the window lost the focus). */
static void input_release_all(double time)
{
    while (input.state.heldKeyCount > 0) {
        int key = input.state.heldKeys[input.state.heldKeyCount - 1];
        if (camera_input_key(&input.state, key, 0, 0, time)) input_steer_attached(time);
    }
    for (int b = 0; b < 8; b++)
        if ((input.state.heldButtons & (1 << b)) && camera_input_button(&input.state, b, 0, time, input_shown_view())) input_steer_attached(time);
}

static void input_count(int front)
{
    pthread_mutex_lock(&input.lock);
    if (front) atomic_fetch_add(&input.focused, 1);
    else input.background++;
    pthread_mutex_unlock(&input.lock);
}

static void input_key(int keycode, int down, double time)
{
    int front = input_focused();
    input_count(front);
    if (keycode < 0 || keycode >= 512) return;
    pthread_mutex_lock(&input.lock);
    int key = input.glfwByScan[keycode], held = 0;
    for (int i = 0; i < input.state.heldKeyCount; i++) held |= input.state.heldKeys[i] == key;
    /* Ups always (a key held as the focus left went up then); downs with the focus, once. */
    if (key > 0 && (front || !down) && !(down && held) && camera_input_key(&input.state, key, input.unityByScan[keycode], down, time))
        input_steer_attached(time);
    pthread_mutex_unlock(&input.lock);
}

static void input_scroll(double dy, double time)
{
    int front = input_focused();
    input_count(front);
    if (!front) return;
    input_pointer();
    pthread_mutex_lock(&input.lock);
    if (camera_input_scroll(&input.state, dy, time)) input_steer_attached(time);
    pthread_mutex_unlock(&input.lock);
}

/* Input thread: a device's vertical scroll valuator, asked for once (again after a change). */
static InputDevice *input_device(int id)
{
    InputDevice *d = &input.devices[id & 255];
    if (d->known) return d;
    memset(d, 0, sizeof *d);
    d->known = 1;
    d->axis = -1;
    uint8_t body[8] = { 0 };
    uint16_t device = (uint16_t)id;
    memcpy(body + 4, &device, 2);
    void *error = NULL;
    uint8_t *r = input.wait_for_reply(input.connection, xi_request(XI_QUERY_DEVICE, 1, body, sizeof body), &error);
    free(error);
    if (!r) return d;
    size_t size = 32 + 4 * (size_t)read32(r + 4), at = 32;
    if (read16(r + 8) > 0 && at + 12 <= size) {
        int classes = read16(r + at + 6), nameLength = read16(r + at + 8);
        at += 12 + (size_t)((nameLength + 3) & ~3);
        int axis = -1;
        double increment = 0;
        unsigned long long absolute = 0;
        for (int k = 0; k < classes && at + 8 <= size; k++) {
            int type = read16(r + at);
            size_t length = 4 * (size_t)read16(r + at + 2);
            if (length < 8 || at + length > size) break;
            /* ScrollClass: number, scroll_type (1 vertical), flags, increment; ValuatorClass: number, ..., mode (1 absolute). */
            if (type == 3 && length >= 24 && read16(r + at + 8) == 1) { axis = read16(r + at + 6); increment = read_fixed(r + at + 16); }
            else if (type == 2 && length >= 44 && read16(r + at + 6) < 64 && r[at + 40] == 1) absolute |= 1ull << read16(r + at + 6);
            at += length;
        }
        if (axis >= 0 && axis < 64 && increment != 0) {
            d->axis = axis;
            d->increment = increment;
            d->absolute = (absolute >> axis) & 1;
        }
    }
    free(r);
    return d;
}

/* Input thread: a raw button (the physical one). */
static void input_button(int detail, int down, int source, double time)
{
    int b = detail >= 1 && detail <= input.buttonMapLength ? input.buttonMap[detail - 1] : detail;
    if (b == 4 || b == 5) {
        /* The wheel, unless its device's scroll valuator gives it (input_motion). */
        if (down && input_device(source)->axis < 0) input_scroll(b == 4 ? 1 : -1, time);
        return;
    }
    if (b < 1 || b == 6 || b == 7) return;
    /* GLFW's: 1 left 0, 3 right 1, 2 middle 2; from 8 on, 3 and up. */
    int glfw = b == 1 ? 0 : b == 2 ? 2 : b == 3 ? 1 : b - 5;
    int front = input_focused();
    input_count(front);
    if (!front && down) return;
    input_pointer();
    pthread_mutex_lock(&input.lock);
    if (down) {
        /* The view holds where the grip is read until its steer is in (moono_camera_grip). */
        CameraView grip;
        moono_camera_grip(1, &grip);
        SteerArea area = { grip.left, grip.bottom, grip.width, grip.height, grip.generation };
        if (camera_input_button(&input.state, glfw, 1, time, area)) input_steer_attached(time);
        moono_camera_grip(0, NULL);
    } else if (camera_input_button(&input.state, glfw, 0, time, input_shown_view())) input_steer_attached(time);
    pthread_mutex_unlock(&input.lock);
}

/* Input thread: raw motion (`e`, `size` bytes): a scroll valuator's wheel turns, and a held pan
 * button's pointer. */
static void input_motion(const uint8_t *e, size_t size, int source, double time)
{
    int words = read16(e + 22);
    if (36 + 4 * (size_t)words > size) return;
    InputDevice *d = input_device(source);
    if (d->axis >= 0 && d->axis / 32 < words && (read32(e + 36 + 4 * (d->axis / 32)) >> (d->axis % 32) & 1)) {
        int index = 0;
        for (int i = 0; i < d->axis; i++) index += read32(e + 36 + 4 * (i / 32)) >> (i % 32) & 1;
        size_t at = 36 + 4 * (size_t)words + 8 * (size_t)index;
        if (at + 8 <= size) {
            double v = read_fixed(e + at), delta = v;
            if (d->absolute) {
                delta = d->hasLast ? v - d->last : 0;
                d->last = v;
                d->hasLast = 1;
            }
            /* Positive increments scroll down (button 5). */
            d->turned += delta / d->increment;
            for (; d->turned >= 1; d->turned -= 1) input_scroll(-1, time);
            for (; d->turned <= -1; d->turned += 1) input_scroll(1, time);
        }
    }
    pthread_mutex_lock(&input.lock);
    int gripped = input.state.steer.grabButton != 0;
    pthread_mutex_unlock(&input.lock);
    if (gripped && input.foreground) input_pointer();
}

static void input_button_map(void)
{
    void *error = NULL;
    uint8_t *r = input.get_pointer_mapping_reply(input.connection, input.get_pointer_mapping(input.connection), &error);
    free(error);
    input.buttonMapLength = 0;
    if (r) {
        int n = r[1];
        if (32 + (size_t)n <= 32 + 4 * (size_t)read32(r + 4)) {
            memcpy(input.buttonMap, r + 32, (size_t)n);
            input.buttonMapLength = n;
        }
        free(r);
    }
}

static void *input_run(void *arg)
{
    (void)arg;
    uint8_t *e;
    while ((e = input.wait_for_event(input.connection))) {
        double time = seconds();
        int type = e[0] & 0x7f;
        if (type == X_GENERIC_EVENT && e[1] == input.opcode) {
            /* xcb puts a generic event's 32 bytes, its full sequence, then the rest. */
            size_t size = 36 + 4 * (size_t)read32(e + 4);
            int kind = read16(e + 8), source = read16(e + 20);
            uint32_t detail = read32(e + 16);
            if (kind == XI_RAW_KEY_PRESS || kind == XI_RAW_KEY_RELEASE) input_key((int)detail, kind == XI_RAW_KEY_PRESS, time);
            else if (kind == XI_RAW_BUTTON_PRESS || kind == XI_RAW_BUTTON_RELEASE) input_button((int)detail, kind == XI_RAW_BUTTON_PRESS, source, time);
            else if (kind == XI_RAW_MOTION) input_motion(e, size, source, time);
            else if (kind == XI_DEVICE_CHANGED || kind == XI_HIERARCHY_CHANGED) memset(input.devices, 0, sizeof input.devices);
        } else if (type == X_FOCUS_IN || type == X_FOCUS_OUT) {
            if (!input_focused()) {
                pthread_mutex_lock(&input.lock);
                input_release_all(time);
                pthread_mutex_unlock(&input.lock);
            }
        } else if (type == X_MAPPING_NOTIFY && e[4] == 2 /* MappingPointer */) input_button_map();
        free(e);
    }
    return NULL;
}

/* Under input.why: the connection and the selections; 0 when raw input is unavailable. */
static int input_open(uint32_t window)
{
    if (!window) { snprintf(input.why, sizeof input.why, "the game's window is not an X11 one (native Wayland gives a client no raw input)"); return 0; }
    if (!(input.library = dlopen("libxcb.so.1", RTLD_NOW | RTLD_LOCAL))) { snprintf(input.why, sizeof input.why, "no libxcb.so.1"); return 0; }
#define XCB(name) if (!(*(void **)&input.name = dlsym(input.library, "xcb_" #name))) { snprintf(input.why, sizeof input.why, "no xcb_" #name); return 0; }
    XCB(connect) XCB(flush) XCB(get_extension_data) XCB(send_request) XCB(wait_for_reply) XCB(request_check) XCB(wait_for_event)
    XCB(change_window_attributes) XCB(get_input_focus) XCB(get_input_focus_reply) XCB(query_pointer) XCB(query_pointer_reply)
    XCB(get_geometry) XCB(get_geometry_reply) XCB(get_pointer_mapping) XCB(get_pointer_mapping_reply)
#undef XCB
    if (!(*(void **)&input.has_error = dlsym(input.library, "xcb_connection_has_error"))) { snprintf(input.why, sizeof input.why, "no xcb_connection_has_error"); return 0; }
    input.connection = input.connect(NULL, NULL);
    if (!input.connection || input.has_error(input.connection)) { snprintf(input.why, sizeof input.why, "no connection to the X server"); return 0; }
    input.window = window;
    /* libxcb ends the connection on a request to an extension the server lacks: asked first. */
    const XcbExtensionReply *x = input.get_extension_data(input.connection, &xinput);
    if (!x || !x->present) { snprintf(input.why, sizeof input.why, "the X server has no X Input Extension"); return 0; }
    input.opcode = x->major_opcode;
    uint8_t version[8] = { 0 };
    uint16_t want[2] = { 2, 2 };
    memcpy(version + 4, want, 4);
    void *error = NULL;
    uint8_t *v = input.wait_for_reply(input.connection, xi_request(XI_QUERY_VERSION, 1, version, sizeof version), &error);
    free(error);
    int major = v ? read16(v + 8) : 0, minor = v ? read16(v + 10) : 0;
    free(v);
    if (major < 2) { snprintf(input.why, sizeof input.why, "the X server's X Input Extension is %d.%d, not 2", major, minor); return 0; }
    error = NULL;
    XcbGeometryReply *g = input.get_geometry_reply(input.connection, input.get_geometry(input.connection, window), &error);
    free(error);
    if (!g) { snprintf(input.why, sizeof input.why, "the game's window is gone"); return 0; }
    input.root = g->root;
    free(g);
    /* Raw keys, buttons and motion of the master devices (a slave's would come twice); a
     * device's change of valuators from all. */
    uint8_t select[28] = { 0 };
    uint16_t masks = 2;
    memcpy(select + 4, &input.root, 4);
    memcpy(select + 8, &masks, 2);
    uint16_t master[2] = { 1 /* XIAllMasterDevices */, 1 }, all[2] = { 0 /* XIAllDevices */, 1 };
    uint32_t rawMask = 1u << XI_RAW_KEY_PRESS | 1u << XI_RAW_KEY_RELEASE | 1u << XI_RAW_BUTTON_PRESS | 1u << XI_RAW_BUTTON_RELEASE | 1u << XI_RAW_MOTION;
    uint32_t changeMask = 1u << XI_DEVICE_CHANGED | 1u << XI_HIERARCHY_CHANGED;
    memcpy(select + 12, master, 4);
    memcpy(select + 16, &rawMask, 4);
    memcpy(select + 20, all, 4);
    memcpy(select + 24, &changeMask, 4);
    XcbCookie selected = { xi_request(XI_SELECT_EVENTS, 0, select, sizeof select) };
    void *refused = input.request_check(input.connection, selected);
    if (refused) { free(refused); snprintf(input.why, sizeof input.why, "XISelectEvents was refused"); return 0; }
    /* The game's window's focus changes, for this connection (the game's own selection stays). */
    uint32_t focusChange = 1u << 21;
    input.change_window_attributes(input.connection, window, 1u << 11 /* CWEventMask */, &focusChange);
    input_button_map();
    input_focused();
    input.flush(input.connection);
    return 1;
}

/* Starts the raw input thread for the game's X11 window `window` (`glfwByScan`, `unityByScan`:
 * GLFW's key and Unity's KeyCode for each of the 512 scancodes, X keycodes here). 1 when it
 * runs; else moono_camera_input_why says why. */
EXPORT int moono_camera_input_start(uintptr_t window, const int *glfwByScan, const int *unityByScan)
{
    if (atomic_load(&input.started) == 0) {
        memcpy(input.glfwByScan, glfwByScan, sizeof input.glfwByScan);
        memcpy(input.unityByScan, unityByScan, sizeof input.unityByScan);
        camera_input_init(&input.state);
        pthread_t thread;
        int ok = input_open((uint32_t)window);
        if (ok && pthread_create(&thread, NULL, input_run, NULL)) { snprintf(input.why, sizeof input.why, "no thread"); ok = 0; }
        if (ok) pthread_detach(thread);
        atomic_store(&input.started, ok ? 1 : -1);
    }
    return atomic_load(&input.started) == 1;
}

/* Unity's KeyCode for each scancode again: the keyboard layout changed (CameraInput). */
EXPORT void moono_camera_input_layout(const int *unityByScan)
{
    pthread_mutex_lock(&input.lock);
    memcpy(input.unityByScan, unityByScan, sizeof input.unityByScan);
    pthread_mutex_unlock(&input.lock);
}

EXPORT const char *moono_camera_input_why(void) { return input.why; }

/* Steer `c` (null: none) from here on; its next frames count the events from now. */
EXPORT void moono_camera_input_attach(Camera *c)
{
    pthread_mutex_lock(&input.lock);
    input.attached = c;
    input.baseReady = 0;
    camera_input_restart(&input.state);
    if (c) {
        pthread_mutex_lock(&c->lock);
        input.handovers = c->handovers;
        pthread_mutex_unlock(&c->lock);
    }
    pthread_mutex_unlock(&input.lock);
}

static void input_detach(Camera *c)
{
    pthread_mutex_lock(&input.lock);
    if (input.attached == c) {
        input.attached = NULL;
        input.baseReady = 0;
    }
    pthread_mutex_unlock(&input.lock);
}

/* The game's camera bindings and zoom limits (CameraSteer.SetBindings' list): 0 when taken. */
EXPORT int moono_camera_input_bindings(const int *data, int length)
{
    pthread_mutex_lock(&input.lock);
    int refused = camera_steer_bindings(&input.state.steer, data, length) != NULL;
    pthread_mutex_unlock(&input.lock);
    return refused ? -1 : 0;
}

/* The game's poll starts at `now` (CameraInput.PollStarting). */
EXPORT void moono_camera_input_poll(double now)
{
    pthread_mutex_lock(&input.lock);
    camera_input_polled(&input.state, now);
    pthread_mutex_unlock(&input.lock);
}

/* The game's window brought an event (`kind`: 0 key, 1 button, 2 scroll; `action` GLFW's, a
 * scroll's sign): 1 and the source's time in *time when the source had it, else 0 and `now`. A
 * key's repeat is X's own, with no raw event: not matched. */
EXPORT int moono_camera_input_took(int kind, int code, int action, double now, double *time)
{
    if (kind == INPUT_KEY && action == 2) { *time = now; return 0; }
    pthread_mutex_lock(&input.lock);
    int matched = camera_input_match(&input.state, kind, code, action, now, time);
    pthread_mutex_unlock(&input.lock);
    return matched;
}

EXPORT int moono_camera_input_took_grab(int button, int action, double now, CameraGrab *grab)
{
    pthread_mutex_lock(&input.lock);
    int matched = camera_input_match_grab(&input.state, button, action, now, grab);
    pthread_mutex_unlock(&input.lock);
    return matched;
}

/* The last event the game took (CameraFrame.inputSequence), mod 65536. */
EXPORT int moono_camera_input_taken(void)
{
    pthread_mutex_lock(&input.lock);
    int taken = input.state.taken;
    pthread_mutex_unlock(&input.lock);
    return taken;
}

typedef struct {
    long long sourced, steered, raced, dropped, background;
    int registered, takenFirst, takenOver;
} InputReport;

/* The counts since the last call; X's raw events are every client's, so none is taken over. */
EXPORT void moono_camera_input_report(InputReport *out)
{
    pthread_mutex_lock(&input.lock);
    *out = (InputReport) { input.state.sourced, input.state.steered, input.state.raced, input.state.dropped, input.background,
        atomic_load(&input.started) == 1 ? 3 : 0, 0, 0 };
    input.state.sourced = input.state.steered = input.state.raced = input.state.dropped = input.background = 0;
    pthread_mutex_unlock(&input.lock);
}

/* The devices taken (bit 0 the keyboard, bit 1 the mouse), none taken over, and the raw events
 * taken with the window focused since the start. */
EXPORT void moono_camera_input_registrations(int *registered, int *takenOver, long long *focused)
{
    *registered = atomic_load(&input.started) == 1 ? 3 : 0;
    *takenOver = 0;
    *focused = atomic_load(&input.focused);
}

/* After the presenter's submission that wrote the handover image completed. Raw input's events
 * the frame did not take move it as they moved the view. */
EXPORT int moono_camera_handover(Camera *c, const CameraFrame *f)
{
    CameraFrame next = *f;
    int version = 0, steering = 0;
    pthread_mutex_lock(&input.lock);
    if (input.attached == c) {
        input.base = *f;
        input.baseReady = 1;
        input.handovers++;
        int changed;
        next = input_steered(f, &changed);
        version = input.state.steer.version;
        steering = 1;
    }
    pthread_mutex_unlock(&input.lock);
    int ok = hand_over(c, &next);
    if (steering) {
        /* An event during the handover was steered against the thread's frame before. */
        pthread_mutex_lock(&input.lock);
        if (input.state.steer.version != version) input_steer_attached(0);
        pthread_mutex_unlock(&input.lock);
    }
    return ok;
}

#ifndef MOONO_NO_TEST_HOOKS
/* ---- The test source (the test hooks' ONI_TEST_CAMERA_INPUT): async-camera.cpp's. A thread of
 * its own plays pan keys and wheel turns as raw input would see them, steering at once, and
 * queues each for the game's window at its next poll (moono_camera_input_test_window), as the
 * window's own event. As X's, its key repeats reach the window only. */
typedef struct { int kind, code, action; double value; } TestEvent;
static pthread_mutex_t testLock = PTHREAD_MUTEX_INITIALIZER;
static TestEvent testQueue[256];
static int testCount;

static void test_event(int kind, int glfw, int unity, int down, int repeat, double value)
{
    double time = seconds();
    int action = down ? repeat ? 2 : 1 : 0;
    pthread_mutex_lock(&input.lock);
    atomic_fetch_add(&input.focused, 1);
    if (kind == INPUT_KEY) {
        if (!repeat && camera_input_key(&input.state, glfw, unity, down, time)) input_steer_attached(time);
    } else {
        if (camera_steer_pointer(&input.state.steer, .5, .5)) input_steer_attached(0);
        if (camera_input_scroll(&input.state, value, time)) input_steer_attached(time);
    }
    pthread_mutex_unlock(&input.lock);
    pthread_mutex_lock(&testLock);
    if (testCount < 256) testQueue[testCount++] = (TestEvent) { kind, glfw, action, value };
    pthread_mutex_unlock(&testLock);
}

static double testNext;
static void test_until(double s)
{
    testNext += s;
    for (double left; (left = testNext - seconds()) > 0;) {
        struct timespec t = { 0, left > .003 ? 1000000 : 100000 };
        nanosleep(&t, NULL);
    }
}

static void *test_play(void *arg)
{
    double length = *(double *)arg, start = seconds();
    free(arg);
    testNext = start;
    /* GLFW's and Unity's W, A, S, D. */
    const int glfw[] = { 87, 65, 83, 68 }, unity[] = { 119, 97, 115, 100 };
    while (seconds() - start < length)
        for (int k = 0; k < 4; k++) {
            test_event(INPUT_KEY, glfw[k], unity[k], 1, 0, 0);
            if (k == 1) {
                test_until(.25);
                test_event(INPUT_SCROLL, 0, 0, 0, 0, 1);
                test_until(.2);
                test_event(INPUT_SCROLL, 0, 0, 0, 0, -1);
                test_until(.05);
            } else test_until(.5);
            for (int i = 0; i < 6; i++) {
                test_until(.033);
                test_event(INPUT_KEY, glfw[k], unity[k], 1, 1, 0);
            }
            test_until(.002);
            test_event(INPUT_KEY, glfw[k], unity[k], 0, 0, 0);
            test_until(.45);
        }
    return NULL;
}

/* Plays pan keys W, A, S, D for `seconds` from now: each held 0.7 s, with a keyboard's
 * auto-repeat in its last 0.2 s, then 0.45 s up; with A a wheel turn up 0.25 s in and one down
 * 0.2 s later. Proves the matching, the steering and the frames' landing, not X's raw input. */
EXPORT void moono_camera_input_test_play(double seconds)
{
    double *arg = malloc(sizeof *arg);
    if (!arg) return;
    *arg = seconds;
    pthread_t thread;
    if (pthread_create(&thread, NULL, test_play, arg)) free(arg);
    else pthread_detach(thread);
}

/* The test source's next event for the game's window: 1 and the event, else 0. */
EXPORT int moono_camera_input_test_window(int *kind, int *code, int *action, double *value)
{
    pthread_mutex_lock(&testLock);
    int any = testCount > 0;
    if (any) {
        TestEvent e = testQueue[0];
        memmove(testQueue, testQueue + 1, sizeof(TestEvent) * (size_t)--testCount);
        *kind = e.kind; *code = e.code; *action = e.action; *value = e.value;
    }
    pthread_mutex_unlock(&testLock);
    return any;
}
#endif
