// A stand-in for libstb, libshaderc_shared, libvma or libglfw that writes down each call with what went in
// and what came out, and passes it on to the library itself, NAME.real.so (on macOS .real.dylib) beside it. For
// scripts/bindings-baseline.py: it sees what a binding hands over, whichever binding that is.
// One file a thread, $LIBRARY_CALL_TRACE/N.txt, numbered in the order the threads first call.
// Compiled against the libraries' official headers, once each: -DSTB, -DSHADERC, -DVMA, -DGLFW (and
// -DVULKAN_DATA, a Vulkan layer, at the end). A function
// left out here is one the player doesn't call; a call of it fails to bind, which shows.
// - Handles are named by the thread that got them and their number there; an address is only null
//   or not; bytes are given by length and hash.
// - Left out, as two runs differ there: a heap's use and budget (the driver's figures).
#include <dlfcn.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include <atomic>
#include <map>
#include <mutex>
#include <string>

#define EXPORT extern "C" __attribute__((visibility("default")))

static void here() {}

[[maybe_unused]] static void* real(const char* function)
{
    static void* library = []
    {
        Dl_info self;
        dladdr((void*)here, &self);
        std::string path = self.dli_fname;
#ifdef __APPLE__
        path = path.substr(0, path.rfind(".dylib")) + ".real.dylib";
#else
        path = path.substr(0, path.find(".so")) + ".real.so";
#endif
        void* l = dlopen(path.c_str(), RTLD_NOW | RTLD_LOCAL);
        if (!l) { fprintf(stderr, "library call trace: %s\n", dlerror()); abort(); }
        return l;
    }();
    void* f = dlsym(library, function);
    if (!f) { fprintf(stderr, "library call trace: no %s\n", function); abort(); }
    return f;
}

static std::mutex lock;
static std::atomic<int> threads{0};
static std::map<uint64_t, std::string> names;

struct Thread
{
    int number = ++threads, given = 0;
    FILE* file;
    Thread()
    {
        const char* folder = getenv("LIBRARY_CALL_TRACE");
        std::string path = std::string(folder ? folder : "/tmp") + "/" + LIBRARY + "-" + std::to_string(number) + ".txt";
        file = fopen(path.c_str(), "w");
        if (!file) { perror(path.c_str()); abort(); }
    }
};
static thread_local Thread thread;

static std::string format(const char* f, ...)
{
    char text[2048];
    va_list a;
    va_start(a, f);
    vsnprintf(text, sizeof text, f, a);
    va_end(a);
    return text;
}

// (Written through at once: nothing is lost when the process is ended.)
static void line(const std::string& text)
{
    fprintf(thread.file, "%s\n", text.c_str());
    fflush(thread.file);
}

[[maybe_unused]] static std::string bytes(const void* data, size_t length)
{
    if (!data) return "null";
    uint64_t h = 0xcbf29ce484222325;
    for (size_t i = 0; i < length; i++) h = (h ^ ((const uint8_t*)data)[i]) * 0x100000001b3;
    return format("%zu bytes %016llx", length, (unsigned long long)h);
}

// The name of a handle; `made`: one just returned (a freed one's value may come again).
template <class T> static std::string handle(T h, bool made = false)
{
    uint64_t value = (uint64_t)h;
    if (!value) return "null";
    std::lock_guard<std::mutex> guard(lock);
    auto& name = names[value];
    if (made || name.empty()) name = "#" + std::to_string(thread.number) + "." + std::to_string(++thread.given);
    return name;
}

[[maybe_unused]] static const char* set(const void* p) { return p ? "set" : "null"; }

#define REAL(name) static auto next = (decltype(&name))real(#name)

#ifdef STB
#include <stb_image.h>
#include <stb_image_write.h>

EXPORT stbi_uc* stbi_load_from_memory(stbi_uc const* buffer, int len, int* x, int* y, int* channels, int desired)
{
    REAL(stbi_load_from_memory);
    std::string in = bytes(buffer, len);
    stbi_uc* r = next(buffer, len, x, y, channels, desired);
    line(format("stbi_load_from_memory(%s, x %s, y %s, channels %s, desired %d) = ", in.c_str(), set(x), set(y), set(channels), desired)
         + (r ? format("%dx%d, %d in the file, ", *x, *y, channels ? *channels : 0) + handle(r, true) + ", " + bytes(r, (size_t)*x * *y * (desired ? desired : *channels)) : "null"));
    return r;
}

EXPORT void stbi_image_free(void* p)
{
    REAL(stbi_image_free);
    line("stbi_image_free(" + handle(p) + ")");
    next(p);
}

EXPORT int stbi_write_jpg_to_func(stbi_write_func* func, void* context, int x, int y, int comp, const void* data, int quality)
{
    REAL(stbi_write_jpg_to_func);
    std::string in = bytes(data, (size_t)x * y * comp);
    struct To { stbi_write_func* func; void* context; std::string written; } to = {func, context, ""};
    int r = next([](void* c, void* d, int n) { auto& t = *(To*)c; t.written.append((char*)d, n); t.func(t.context, d, n); }, &to, x, y, comp, data, quality);
    line(format("stbi_write_jpg_to_func(%dx%d, %d channels, ", x, y, comp) + in + format(", quality %d) = %d, ", quality, r) + bytes(to.written.data(), to.written.size()));
    return r;
}
#endif

#ifdef SHADERC
#include <shaderc/shaderc.h>

EXPORT shaderc_compiler_t shaderc_compiler_initialize(void)
{
    REAL(shaderc_compiler_initialize);
    auto r = next();
    line("shaderc_compiler_initialize() = " + handle(r, true));
    return r;
}

EXPORT shaderc_compile_options_t shaderc_compile_options_initialize(void)
{
    REAL(shaderc_compile_options_initialize);
    auto r = next();
    line("shaderc_compile_options_initialize() = " + handle(r, true));
    return r;
}

#define RELEASE(name, type) EXPORT void name(type h) { REAL(name); line(#name "(" + handle(h) + ")"); next(h); }
RELEASE(shaderc_compiler_release, shaderc_compiler_t)
RELEASE(shaderc_compile_options_release, shaderc_compile_options_t)
RELEASE(shaderc_result_release, shaderc_compilation_result_t)
RELEASE(shaderc_compile_options_set_suppress_warnings, shaderc_compile_options_t)

#define OPTION(name, type) EXPORT void name(shaderc_compile_options_t o, type v) { REAL(name); line(#name "(" + handle(o) + format(", %d)", (int)v)); next(o, v); }
OPTION(shaderc_compile_options_set_source_language, shaderc_source_language)
OPTION(shaderc_compile_options_set_target_spirv, shaderc_spirv_version)
OPTION(shaderc_compile_options_set_optimization_level, shaderc_optimization_level)

EXPORT void shaderc_compile_options_set_target_env(shaderc_compile_options_t o, shaderc_target_env e, uint32_t version)
{
    REAL(shaderc_compile_options_set_target_env);
    line("shaderc_compile_options_set_target_env(" + handle(o) + format(", %d, %u)", (int)e, version));
    next(o, e, version);
}

#define COMPILE(name) \
    EXPORT shaderc_compilation_result_t name(const shaderc_compiler_t c, const char* source, size_t length, shaderc_shader_kind kind, const char* file, const char* entry, \
                                             const shaderc_compile_options_t o) \
    { \
        REAL(name); \
        auto r = next(c, source, length, kind, file, entry, o); \
        line(#name "(" + handle(c) + ", " + bytes(source, length) + format(", %d, \"%s\", \"%s\", ", (int)kind, file, entry) + handle(o) + ") = " + handle(r, true)); \
        return r; \
    }
COMPILE(shaderc_compile_into_spv)
COMPILE(shaderc_compile_into_preprocessed_text)

EXPORT shaderc_compilation_status shaderc_result_get_compilation_status(const shaderc_compilation_result_t r)
{
    REAL(shaderc_result_get_compilation_status);
    auto s = next(r);
    line("shaderc_result_get_compilation_status(" + handle(r) + format(") = %d", (int)s));
    return s;
}

EXPORT const char* shaderc_result_get_error_message(const shaderc_compilation_result_t r)
{
    REAL(shaderc_result_get_error_message);
    auto s = next(r);
    line("shaderc_result_get_error_message(" + handle(r) + format(") = \"%s\"", s));
    return s;
}

EXPORT size_t shaderc_result_get_length(const shaderc_compilation_result_t r)
{
    REAL(shaderc_result_get_length);
    auto n = next(r);
    line("shaderc_result_get_length(" + handle(r) + format(") = %zu", n));
    return n;
}

EXPORT const char* shaderc_result_get_bytes(const shaderc_compilation_result_t r)
{
    REAL(shaderc_result_get_bytes);
    static auto length = (decltype(&shaderc_result_get_length))real("shaderc_result_get_length");
    auto b = next(r);
    line("shaderc_result_get_bytes(" + handle(r) + ") = " + bytes(b, length(r)));
    return b;
}
#endif

#ifdef GLFW
#include <type_traits>
#define GLFW_INCLUDE_VULKAN
#include <GLFW/glfw3.h>

// glfw3native.h's of X11 and Cocoa, without their headers. (Its others are left out: a call of one shows.)
extern "C"
{
#ifdef __APPLE__
    GLFWAPI uint32_t glfwGetCocoaMonitor(GLFWmonitor*);
    GLFWAPI void* glfwGetCocoaWindow(GLFWwindow*);
    GLFWAPI void* glfwGetCocoaView(GLFWwindow*);
#else
    GLFWAPI void* glfwGetX11Display(void);
    GLFWAPI unsigned long glfwGetX11Adapter(GLFWmonitor*);
    GLFWAPI unsigned long glfwGetX11Monitor(GLFWmonitor*);
    GLFWAPI unsigned long glfwGetX11Window(GLFWwindow*);
#endif
    // RocketWerkz's fork's, which GLFW's own header doesn't have.
    GLFWAPI void* glfwSetScrollDetailCallback(GLFWwindow*, void*);
    GLFWAPI void* glfwSetTrackpadZoomCallback(GLFWwindow*, void*);
    GLFWAPI void* glfwSetTrackpadRotateCallback(GLFWwindow*, void*);
}

static std::string quoted(const char* s) { return s ? "\"" + std::string(s) + "\"" : "null"; }

template <class T> static std::string value(T v)
{
    if constexpr (std::is_same_v<T, const char*>) return quoted(v);
    else if constexpr (std::is_same_v<T, GLFWwindow*> || std::is_same_v<T, GLFWmonitor*> || std::is_same_v<T, GLFWcursor*>) return handle(v);
    else if constexpr (std::is_same_v<T, const GLFWimage*>) return v ? format("{%dx%d, ", v->width, v->height) + bytes(v->pixels, (size_t)v->width * v->height * 4) + "}" : "null";
    else if constexpr (std::is_same_v<T, const GLFWvidmode*>)
        return v ? format("{%dx%d, bits %d %d %d, %d Hz}", v->width, v->height, v->redBits, v->greenBits, v->blueBits, v->refreshRate) : "null";
    else if constexpr (std::is_pointer_v<T>) return set((const void*)v);
    else if constexpr (std::is_floating_point_v<T>) return format("%.9g", (double)v);
    else return format("%lld", (long long)v);
}

// What a pointer to a number was given.
template <class T> static std::string given(T v)
{
    if constexpr (std::is_same_v<T, int*> || std::is_same_v<T, float*> || std::is_same_v<T, double*> || std::is_same_v<T, uint32_t*>)
        return v ? ", " + value(*v) : "";
    else return "";
}

static thread_local int depth;

// Any function of GLFW's: its arguments, what it returned, what it wrote. A call made from inside
// another (from a callback) is indented, before the line of the one it was made in.
template <class Name, class F> struct Call;
template <class Name, class R, class... A> struct Call<Name, R(A...)>
{
    static R call(A... a)
    {
        static auto next = (R(*)(A...))real(Name::text);
        std::string in;
        ((in += (in.empty() ? "" : ", ") + value(a)), ...);
        in = std::string(Name::text) + "(" + in + ")";
        std::string indent(2 * depth, ' ');
        depth++;
        if constexpr (std::is_void_v<R>)
        {
            next(a...);
            depth--;
            line(indent + in + written(a...));
        }
        else
        {
            R r = next(a...);
            depth--;
            constexpr bool made = std::is_same_v<R, GLFWwindow*> || std::is_same_v<R, GLFWcursor*>;
            std::string result;
            if constexpr (made) result = handle(r, true);
            else result = value(r);
            line(indent + in + " = " + result + written(a...));
            return r;
        }
    }

    static std::string written(A... a)
    {
        std::string out;
        ((out += given(a)), ...);
        return out.empty() ? "" : " gave" + out.substr(1);
    }
};

// Each under its own name (an ifunc: the wrapper has the signature of glfw3.h's declaration).
#ifdef __APPLE__
// (Apple's linker has no ifunc: a jump through a pointer.)
#define FUNCTION(name) \
    struct name_##name { static constexpr const char* text = #name; }; \
    extern "C" { __attribute__((used, visibility("hidden"))) decltype(&name) slot_##name = Call<name_##name, decltype(name)>::call; } \
    asm(".text\n.globl _" #name "\n.p2align 2\n_" #name ":\nadrp x16, _slot_" #name "@PAGE\nldr x16, [x16, _slot_" #name "@PAGEOFF]\nbr x16");
#else
#define FUNCTION(name) \
    struct name_##name { static constexpr const char* text = #name; }; \
    extern "C" { static decltype(&name) resolve_##name() { return Call<name_##name, decltype(name)>::call; } } \
    extern "C" __attribute__((visibility("default"), ifunc("resolve_" #name))) decltype(name) name;
#endif
#include <glfw-functions.inc> // headers.sh
#ifdef __APPLE__
FUNCTION(glfwGetCocoaMonitor)
FUNCTION(glfwGetCocoaWindow)
FUNCTION(glfwGetCocoaView)
#else
FUNCTION(glfwGetX11Display)
FUNCTION(glfwGetX11Adapter)
FUNCTION(glfwGetX11Monitor)
FUNCTION(glfwGetX11Window)
#endif
FUNCTION(glfwSetScrollDetailCallback)
FUNCTION(glfwSetTrackpadZoomCallback)
FUNCTION(glfwSetTrackpadRotateCallback)
#endif

#ifdef VMA
#define VK_NO_PROTOTYPES
#define VMA_STATIC_VULKAN_FUNCTIONS 0
#define VMA_DYNAMIC_VULKAN_FUNCTIONS 1
#include <vk_mem_alloc.h>

static std::string symbol(void* f)
{
    Dl_info at;
    if (!f || !dladdr(f, &at)) return set(f);
    const char* file = strrchr(at.dli_fname, '/');
    return std::string(at.dli_sname ? at.dli_sname : "?") + " of " + (file ? file + 1 : at.dli_fname);
}

EXPORT VkResult vmaCreateAllocator(const VmaAllocatorCreateInfo* i, VmaAllocator* allocator)
{
    REAL(vmaCreateAllocator);
    std::string limits = "null", functions = "null";
    if (auto f = i->pVulkanFunctions)
    {
        // The two entry points VMA loads the others through, then any other that is given.
        functions = "instance " + symbol((void*)f->vkGetInstanceProcAddr) + ", device " + symbol((void*)f->vkGetDeviceProcAddr) + ", others";
        for (size_t n = 2; n < sizeof *f / sizeof(void*); n++)
            if (((void* const*)f)[n]) functions += format(" %zu", n);
        if (i->pHeapSizeLimit)
        {
            VkPhysicalDeviceMemoryProperties memory;
            ((PFN_vkGetPhysicalDeviceMemoryProperties)f->vkGetInstanceProcAddr(i->instance, "vkGetPhysicalDeviceMemoryProperties"))(i->physicalDevice, &memory);
            limits.clear();
            for (uint32_t n = 0; n < memory.memoryHeapCount; n++) limits += format("%llu ", (unsigned long long)i->pHeapSizeLimit[n]);
        }
    }
    auto r = next(i, allocator);
    line(format("vmaCreateAllocator(flags %u, physicalDevice %s, device %s, preferredLargeHeapBlockSize %llu, pAllocationCallbacks %s, pDeviceMemoryCallbacks %s, ",
                i->flags, set(i->physicalDevice), set(i->device), (unsigned long long)i->preferredLargeHeapBlockSize, set(i->pAllocationCallbacks), set(i->pDeviceMemoryCallbacks))
         + "pHeapSizeLimit " + limits + ", pVulkanFunctions " + functions
         + format(", instance %s, vulkanApiVersion %u, pTypeExternalMemoryHandleTypes %s) = %d, ", set(i->instance), i->vulkanApiVersion, set(i->pTypeExternalMemoryHandleTypes), r)
         + handle(*allocator, true));
    return r;
}

EXPORT void vmaDestroyAllocator(VmaAllocator a)
{
    REAL(vmaDestroyAllocator);
    line("vmaDestroyAllocator(" + handle(a) + ")");
    next(a);
}

EXPORT void vmaGetHeapBudgets(VmaAllocator a, VmaBudget* b)
{
    REAL(vmaGetHeapBudgets);
    next(a, b);
    line("vmaGetHeapBudgets(" + handle(a) + format(") = blocks %u, allocations %u, block bytes %llu, allocation bytes %llu", b->statistics.blockCount, b->statistics.allocationCount,
                                                   (unsigned long long)b->statistics.blockBytes, (unsigned long long)b->statistics.allocationBytes));
}

static std::string wanted(const VmaAllocationCreateInfo* a)
{
    return format("flags %u, usage %d, requiredFlags %u, preferredFlags %u, memoryTypeBits %u, pool %s, pUserData %s, priority %g, minAlignment %llu", a->flags, (int)a->usage,
                  a->requiredFlags, a->preferredFlags, a->memoryTypeBits, set(a->pool), set(a->pUserData), a->priority, (unsigned long long)a->minAlignment);
}

static std::string got(VkResult r, uint64_t resource, VmaAllocation a, const VmaAllocationInfo* i)
{
    std::string s = format("%d, ", r) + handle(resource, r == VK_SUCCESS) + ", " + handle(a, r == VK_SUCCESS);
    if (r != VK_SUCCESS || !i) return s + (i ? "" : ", info null");
    return s + format(", type %u, offset %llu, size %llu, %s, pUserData %s, pName %s", i->memoryType, (unsigned long long)i->offset, (unsigned long long)i->size,
                      i->pMappedData ? "mapped" : "not mapped", set(i->pUserData), set(i->pName));
}

EXPORT VkResult vmaCreateBuffer(VmaAllocator a, const VkBufferCreateInfo* b, const VmaAllocationCreateInfo* c, VkBuffer* buffer, VmaAllocation* allocation, VmaAllocationInfo* info)
{
    REAL(vmaCreateBuffer);
    auto r = next(a, b, c, buffer, allocation, info);
    line("vmaCreateBuffer(" + handle(a) + format(", {sType %d, pNext %s, flags %u, size %llu, usage %u, sharingMode %d, queueFamilyIndexCount %u}, {", (int)b->sType, set(b->pNext), b->flags,
                                                 (unsigned long long)b->size, b->usage, (int)b->sharingMode, b->queueFamilyIndexCount)
         + wanted(c) + "}) = " + got(r, (uint64_t)*buffer, *allocation, info));
    return r;
}

EXPORT VkResult vmaCreateImage(VmaAllocator a, const VkImageCreateInfo* i, const VmaAllocationCreateInfo* c, VkImage* image, VmaAllocation* allocation, VmaAllocationInfo* info)
{
    REAL(vmaCreateImage);
    auto r = next(a, i, c, image, allocation, info);
    line("vmaCreateImage(" + handle(a) + format(", {sType %d, pNext %s, flags %u, %dD, format %d, %ux%ux%u, levels %u, layers %u, samples %d, tiling %d, usage %u, sharingMode %d, "
                                                "queueFamilyIndexCount %u, initialLayout %d}, {", (int)i->sType, set(i->pNext), i->flags, (int)i->imageType + 1, (int)i->format, i->extent.width,
                                                i->extent.height, i->extent.depth, i->mipLevels, i->arrayLayers, (int)i->samples, (int)i->tiling, i->usage, (int)i->sharingMode,
                                                i->queueFamilyIndexCount, (int)i->initialLayout)
         + wanted(c) + "}) = " + got(r, (uint64_t)*image, *allocation, info));
    return r;
}

EXPORT void vmaDestroyBuffer(VmaAllocator a, VkBuffer b, VmaAllocation m)
{
    REAL(vmaDestroyBuffer);
    line("vmaDestroyBuffer(" + handle(a) + ", " + handle((uint64_t)b) + ", " + handle(m) + ")");
    next(a, b, m);
}

EXPORT void vmaDestroyImage(VmaAllocator a, VkImage i, VmaAllocation m)
{
    REAL(vmaDestroyImage);
    line("vmaDestroyImage(" + handle(a) + ", " + handle((uint64_t)i) + ", " + handle(m) + ")");
    next(a, i, m);
}

#define RANGE(name) \
    EXPORT VkResult name(VmaAllocator a, VmaAllocation m, VkDeviceSize offset, VkDeviceSize size) \
    { \
        REAL(name); \
        auto r = next(a, m, offset, size); \
        line(#name "(" + handle(a) + ", " + handle(m) + format(", %llu, %llu) = %d", (unsigned long long)offset, (unsigned long long)size, r)); \
        return r; \
    }
RANGE(vmaFlushAllocation)
RANGE(vmaInvalidateAllocation)
#endif

#ifdef VULKAN_DATA
// Not a stand-in but a Vulkan layer, for what LunarG's api_dump shows as an address or a
// placeholder: the words of shader modules, and the descriptors a push through an update template
// reads, found as the driver finds them, by the template's entries.
#include <vulkan/vk_layer.h>
#include <vulkan/vulkan.h>

#include <vector>

struct Next
{
    VkInstance made;  // null for a device
    PFN_vkGetInstanceProcAddr instance;
    PFN_vkGetDeviceProcAddr device;
};
static std::mutex layer;
static std::map<void*, Next> nexts;  // by the dispatch table a dispatchable handle begins with
static std::map<uint64_t, std::vector<VkDescriptorUpdateTemplateEntry>> templates;

static Next next_of(const void* dispatchable)
{
    std::lock_guard<std::mutex> guard(layer);
    return nexts.at(*(void* const*)dispatchable);
}

// The next layer's or the driver's function, looked up for the device or a command buffer of it.
// (The loader gives a command buffer its device's table.)
#define NEXT(handle, device, name) ((PFN_##name)next_of(handle).device(device, #name))

template <class Info> static Info* link_info(const void* next, VkStructureType type)
{
    for (auto* s = (VkBaseOutStructure*)next; s; s = s->pNext)
        if (s->sType == type && ((Info*)s)->function == VK_LAYER_LINK_INFO) return (Info*)s;
    return nullptr;
}

static VKAPI_ATTR VkResult VKAPI_CALL create_instance(const VkInstanceCreateInfo* info, const VkAllocationCallbacks* allocator, VkInstance* instance)
{
    auto* link = link_info<VkLayerInstanceCreateInfo>(info->pNext, VK_STRUCTURE_TYPE_LOADER_INSTANCE_CREATE_INFO);
    if (!link) return VK_ERROR_INITIALIZATION_FAILED;
    auto get = link->u.pLayerInfo->pfnNextGetInstanceProcAddr;
    link->u.pLayerInfo = link->u.pLayerInfo->pNext;
    VkResult r = ((PFN_vkCreateInstance)get(nullptr, "vkCreateInstance"))(info, allocator, instance);
    if (r != VK_SUCCESS) return r;
    std::lock_guard<std::mutex> guard(layer);
    nexts[*(void**)*instance] = {*instance, get, nullptr};
    return r;
}

static VKAPI_ATTR VkResult VKAPI_CALL create_device(VkPhysicalDevice gpu, const VkDeviceCreateInfo* info, const VkAllocationCallbacks* allocator, VkDevice* device)
{
    auto* link = link_info<VkLayerDeviceCreateInfo>(info->pNext, VK_STRUCTURE_TYPE_LOADER_DEVICE_CREATE_INFO);
    if (!link) return VK_ERROR_INITIALIZATION_FAILED;
    auto get = link->u.pLayerInfo->pfnNextGetInstanceProcAddr;
    auto get_device = link->u.pLayerInfo->pfnNextGetDeviceProcAddr;
    link->u.pLayerInfo = link->u.pLayerInfo->pNext;
    VkResult r = ((PFN_vkCreateDevice)get(next_of(gpu).made, "vkCreateDevice"))(gpu, info, allocator, device);
    if (r != VK_SUCCESS) return r;
    std::lock_guard<std::mutex> guard(layer);
    nexts[*(void**)*device] = {nullptr, get, get_device};
    return r;
}

static VKAPI_ATTR VkResult VKAPI_CALL create_shader_module(VkDevice device, const VkShaderModuleCreateInfo* info, const VkAllocationCallbacks* allocator, VkShaderModule* module)
{
    VkResult r = NEXT(device, device, vkCreateShaderModule)(device, info, allocator, module);
    line("vkCreateShaderModule(" + bytes(info->pCode, info->codeSize) + format(") = %d", r));
    return r;
}

// What a descriptor names is known by the thread that made it and its number there.
#define NAMED(function, vk, Info, Handle)\
    static VKAPI_ATTR VkResult VKAPI_CALL function(VkDevice device, const Info* info, const VkAllocationCallbacks* allocator, Handle* made) \
    {                                                                                                                                \
        VkResult r = NEXT(device, device, vk)(device, info, allocator, made);                                                        \
        line(#vk " = " + (r == VK_SUCCESS ? handle(*made, true) : format("%d", r)));                                                 \
        return r;                                                                                                                    \
    }
NAMED(create_buffer, vkCreateBuffer, VkBufferCreateInfo, VkBuffer)
NAMED(create_image_view, vkCreateImageView, VkImageViewCreateInfo, VkImageView)
NAMED(create_sampler, vkCreateSampler, VkSamplerCreateInfo, VkSampler)

static VKAPI_ATTR VkResult VKAPI_CALL create_template(VkDevice device, const VkDescriptorUpdateTemplateCreateInfo* info, const VkAllocationCallbacks* allocator, VkDescriptorUpdateTemplate* made)
{
    VkResult r = NEXT(device, device, vkCreateDescriptorUpdateTemplate)(device, info, allocator, made);
    if (r != VK_SUCCESS) return r;
    line("vkCreateDescriptorUpdateTemplate = " + handle(*made, true));
    std::lock_guard<std::mutex> guard(layer);
    templates[(uint64_t)*made].assign(info->pDescriptorUpdateEntries, info->pDescriptorUpdateEntries + info->descriptorUpdateEntryCount);
    return r;
}

// The fields a descriptor's type has the driver read; the others may hold anything.
static std::string descriptor(VkDescriptorType type, const void* at)
{
    auto* image = (const VkDescriptorImageInfo*)at;
    auto* buffer = (const VkDescriptorBufferInfo*)at;
    switch (type)
    {
        case VK_DESCRIPTOR_TYPE_SAMPLER: return "sampler " + handle(image->sampler);
        case VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER: return "sampler " + handle(image->sampler) + ", view " + handle(image->imageView) + format(", layout %d", image->imageLayout);
        case VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE:
        case VK_DESCRIPTOR_TYPE_STORAGE_IMAGE: return "view " + handle(image->imageView) + format(", layout %d", image->imageLayout);
        case VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER:
        case VK_DESCRIPTOR_TYPE_STORAGE_BUFFER:
            return "buffer " + handle(buffer->buffer) + format(", offset %llu, range %llu", (unsigned long long)buffer->offset, (unsigned long long)buffer->range);
        default: fprintf(stderr, "library call trace: descriptor type %d isn't written down\n", type); abort();
    }
}

static PFN_vkCmdPushDescriptorSetWithTemplateKHR push_next;

static VKAPI_ATTR void VKAPI_CALL push_with_template(VkCommandBuffer buffer, VkDescriptorUpdateTemplate with, VkPipelineLayout layout, uint32_t set, const void* data)
{
    std::vector<VkDescriptorUpdateTemplateEntry> entries;
    {
        std::lock_guard<std::mutex> guard(layer);
        entries = templates.at((uint64_t)with);
    }
    std::string text = "vkCmdPushDescriptorSetWithTemplateKHR(" + handle(with) + format(", set %u)", set);
    for (auto& e : entries)
        for (uint32_t i = 0; i < e.descriptorCount; i++)
            text += format("\n    binding %u[%u], type %d: ", e.dstBinding, e.dstArrayElement + i, e.descriptorType) + descriptor(e.descriptorType, (const char*)data + e.offset + i * e.stride);
    line(text);
    push_next(buffer, with, layout, set, data);
}

EXPORT VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vkGetDeviceProcAddr(VkDevice device, const char* name)
{
    std::string n = name;
    auto theirs = next_of(device).device(device, name);
    if (n == "vkGetDeviceProcAddr") return (PFN_vkVoidFunction)vkGetDeviceProcAddr;
    if (!theirs) return nullptr;
    if (n == "vkCreateShaderModule") return (PFN_vkVoidFunction)create_shader_module;
    if (n == "vkCreateBuffer") return (PFN_vkVoidFunction)create_buffer;
    if (n == "vkCreateImageView") return (PFN_vkVoidFunction)create_image_view;
    if (n == "vkCreateSampler") return (PFN_vkVoidFunction)create_sampler;
    if (n == "vkCreateDescriptorUpdateTemplate" || n == "vkCreateDescriptorUpdateTemplateKHR") return (PFN_vkVoidFunction)create_template;
    if (n == "vkCmdPushDescriptorSetWithTemplateKHR" || n == "vkCmdPushDescriptorSetWithTemplate")
    {
        push_next = (PFN_vkCmdPushDescriptorSetWithTemplateKHR)theirs;
        return (PFN_vkVoidFunction)push_with_template;
    }
    return theirs;
}

EXPORT VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL vkGetInstanceProcAddr(VkInstance instance, const char* name)
{
    std::string n = name;
    if (n == "vkCreateInstance") return (PFN_vkVoidFunction)create_instance;
    if (n == "vkGetInstanceProcAddr") return (PFN_vkVoidFunction)vkGetInstanceProcAddr;
    if (n == "vkCreateDevice") return (PFN_vkVoidFunction)create_device;
    if (n == "vkGetDeviceProcAddr") return (PFN_vkVoidFunction)vkGetDeviceProcAddr;
    return instance ? next_of(instance).instance(instance, name) : nullptr;
}

EXPORT VKAPI_ATTR VkResult VKAPI_CALL vkNegotiateLoaderLayerInterfaceVersion(VkNegotiateLayerInterface* v)
{
    v->loaderLayerInterfaceVersion = 2;
    v->pfnGetInstanceProcAddr = vkGetInstanceProcAddr;
    v->pfnGetDeviceProcAddr = vkGetDeviceProcAddr;
    v->pfnGetPhysicalDeviceProcAddr = nullptr;
    return VK_SUCCESS;
}
#endif
