/* A Mach-O core of this process, written by itself (crash_core_mac.h; ARCHITECTURE §7, "On
 * macOS"): the dump when createdump may not read the game, which macOS allows a debugger only
 * with Developer Tools access (task_for_pid). A process may always read its own task.
 *
 * What it holds, as a minidump would: every thread's registers (LC_THREAD, ARM_THREAD_STATE64 on
 * arm64, x86_THREAD_STATE64 on x86_64; the crashed thread's from its fault), each thread's stack from its stack pointer up, 1 KB around
 * each register value that points into readable memory, and dyld's record of the loaded images,
 * each image's header page, with an "all image infos" LC_NOTE (lldb's corefile format: path, UUID
 * and load address of each image), so `lldb --core` loads the binaries from disk. With `heap`, all
 * writable memory too (--crash-dumps full). No runtime data for SOS: native frames only.
 *
 * It runs on a thread of its own (crash_mac.c's formatter) and suspends the others while it
 * writes; it allocates nothing (static tables, write(2)). */

#define _DARWIN_C_SOURCE
#include <errno.h>
#include <mach-o/dyld.h>
#include <mach-o/dyld_images.h>
#include <mach-o/loader.h>
#include <mach/mach.h>
#include <mach/mach_vm.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>
#include "crash_core_mac.h"

#if defined(__aarch64__) || defined(__x86_64__)

/* The thread state of the core's CPU: its flavor, and the registers whose values are kept 1 KB
 * around (memory they point into: the general registers, the program counter, the link). */
#if defined(__aarch64__)
typedef arm_thread_state64_t state_t;
#define STATE_FLAVOR ARM_THREAD_STATE64
#define STATE_COUNT ARM_THREAD_STATE64_COUNT
#define CORE_CPU CPU_TYPE_ARM64
#define CORE_SUBTYPE CPU_SUBTYPE_ARM64_ALL
#define STATE_SP(s) ((uint64_t)arm_thread_state64_get_sp(s))
#else
typedef x86_thread_state64_t state_t;
#define STATE_FLAVOR x86_THREAD_STATE64
#define STATE_COUNT x86_THREAD_STATE64_COUNT
#define CORE_CPU CPU_TYPE_X86_64
#define CORE_SUBTYPE CPU_SUBTYPE_X86_64_ALL
#define STATE_SP(s) ((s).__rsp)
#endif

#define RANGES_MOST 16384
#define THREADS_MOST 512
#define IMAGES_MOST 2048
#define STACK_MOST (1u << 20)

typedef struct { uint64_t start, end; uint32_t prot; } range_t;

static range_t ranges[RANGES_MOST];
static int range_count;

static void add_range(uint64_t start, uint64_t end, uint32_t prot)
{
    if (end <= start || range_count >= RANGES_MOST) return;
    ranges[range_count].start = start & ~(uint64_t)4095;
    ranges[range_count].end = (end + 4095) & ~(uint64_t)4095;
    ranges[range_count].prot = prot;
    range_count++;
}

/* The region holding `at`: its bounds and protection; 0 when `at` is in none. */
static int region_of(uint64_t at, uint64_t *start, uint64_t *end, uint32_t *prot)
{
    mach_vm_address_t address = at;
    mach_vm_size_t size = 0;
    vm_region_basic_info_data_64_t info;
    mach_msg_type_number_t count = VM_REGION_BASIC_INFO_COUNT_64;
    mach_port_t object = MACH_PORT_NULL;
    if (mach_vm_region(mach_task_self(), &address, &size, VM_REGION_BASIC_INFO_64, (vm_region_info_t)&info, &count, &object) != KERN_SUCCESS) return 0;
    if (address > at) return 0;
    *start = address;
    *end = address + size;
    *prot = (uint32_t)info.protection;
    return 1;
}

static void add_around(uint64_t value, uint64_t before, uint64_t after)
{
    uint64_t start, end;
    uint32_t prot;
    if (value < 4096 || !region_of(value, &start, &end, &prot) || !(prot & VM_PROT_READ)) return;
    uint64_t from = value > start + before ? value - before : start, to = value + after < end ? value + after : end;
    add_range(from, to, prot);
}

static int by_start(const void *a, const void *b)
{
    const range_t *x = a, *y = b;
    return x->start < y->start ? -1 : x->start > y->start;
}

/* Sorted, overlaps joined. */
static void merge_ranges(void)
{
    /* insertion sort is enough for the counts here, and needs no allocation */
    for (int i = 1; i < range_count; i++)
    {
        range_t r = ranges[i];
        int j = i - 1;
        while (j >= 0 && by_start(&ranges[j], &r) > 0) { ranges[j + 1] = ranges[j]; j--; }
        ranges[j + 1] = r;
    }
    int n = 0;
    for (int i = 0; i < range_count; i++)
    {
        if (n && ranges[i].start <= ranges[n - 1].end)
        {
            if (ranges[i].end > ranges[n - 1].end) ranges[n - 1].end = ranges[i].end;
            ranges[n - 1].prot |= ranges[i].prot;
        }
        else ranges[n++] = ranges[i];
    }
    range_count = n;
}

static size_t read_own(uint64_t at, void *to, size_t n)
{
    mach_vm_size_t got = 0;
    if (mach_vm_read_overwrite(mach_task_self(), (mach_vm_address_t)at, (mach_vm_size_t)n, (mach_vm_address_t)(uintptr_t)to, &got) != KERN_SUCCESS) return 0;
    return (size_t)got;
}

static int put_all(int fd, const void *data, size_t n)
{
    const unsigned char *p = data;
    while (n)
    {
        ssize_t w = write(fd, p, n);
        if (w < 0 && errno == EINTR) continue;
        if (w <= 0) return 0;
        p += w;
        n -= (size_t)w;
    }
    return 1;
}

/* lldb's "all image infos" LC_NOTE (lldb/source/Plugins/ObjectFile/Mach-O, version 1). */
typedef struct
{
    uint32_t version, imgcount;
    uint64_t entries_fileoff;
    uint32_t entries_size, unused;
} image_infos_header_t;

typedef struct
{
    uint64_t filepath_offset;
    uint8_t uuid[16];
    uint64_t load_address;
    uint64_t seg_addrs_offset;
    uint32_t segment_count;
    uint32_t unused;
} image_entry_t;

/* An entry's segments: name and load address (lldb's segment_vmaddr). The lldb on the macOS 15
 * runner (Xcode 16's) loaded no image of a note without them; macOS 26's takes the header's
 * load address alone. */
typedef struct
{
    char name[16];
    uint64_t vmaddr;
    uint64_t unused;
} segment_vmaddr_t;

#define SEGMENTS_MOST (IMAGES_MOST * 8)
static segment_vmaddr_t segments[SEGMENTS_MOST];
static image_entry_t entries[IMAGES_MOST];
static char paths[IMAGES_MOST * 160];
static thread_act_t threads_held[THREADS_MOST];
static state_t states[THREADS_MOST];
static unsigned char buffer[1 << 16];

static void uuid_of(const struct mach_header_64 *h, uint8_t *uuid)
{
    memset(uuid, 0, 16);
    struct mach_header_64 header;
    if (read_own((uint64_t)(uintptr_t)h, &header, sizeof header) != sizeof header || header.magic != MH_MAGIC_64) return;
    uint64_t at = (uint64_t)(uintptr_t)h + sizeof header;
    for (uint32_t i = 0; i < header.ncmds && i < 512; i++)
    {
        struct load_command lc;
        if (read_own(at, &lc, sizeof lc) != sizeof lc || lc.cmdsize < sizeof lc) return;
        if (lc.cmd == LC_UUID)
        {
            struct uuid_command u;
            if (read_own(at, &u, sizeof u) == sizeof u) memcpy(uuid, u.uuid, 16);
            return;
        }
        at += lc.cmdsize;
    }
}

/* The image's segments at their load addresses into segments[first...]; how many. */
static uint32_t segments_of(uint64_t at_header, uint32_t first)
{
    struct mach_header_64 header;
    if (read_own(at_header, &header, sizeof header) != sizeof header || header.magic != MH_MAGIC_64) return 0;
    uint64_t text = 0, n = 0;
    int have_text = 0;
    for (int pass = 0; pass < 2; pass++)
    {
        uint64_t at = at_header + sizeof header;
        for (uint32_t i = 0; i < header.ncmds && i < 512; i++)
        {
            struct segment_command_64 seg;
            if (read_own(at, &seg, sizeof(struct load_command)) != sizeof(struct load_command) || seg.cmdsize < sizeof(struct load_command)) break;
            if (seg.cmd == LC_SEGMENT_64 && read_own(at, &seg, sizeof seg) == sizeof seg)
            {
                if (pass == 0 && strncmp(seg.segname, "__TEXT", 16) == 0) { text = seg.vmaddr; have_text = 1; }
                if (pass == 1 && have_text && strncmp(seg.segname, "__PAGEZERO", 16) != 0 && first + n < SEGMENTS_MOST)
                {
                    memcpy(segments[first + n].name, seg.segname, 16);
                    segments[first + n].vmaddr = seg.vmaddr - text + at_header;
                    segments[first + n].unused = 0;
                    n++;
                }
            }
            at += seg.cmdsize;
        }
        if (!have_text) return 0;
    }
    return (uint32_t)n;
}

uint64_t crash_core_write(int fd, uint64_t crashed_thread, const void *crashed_state, int heap)
{
    range_count = 0;
    thread_act_array_t list = NULL;
    mach_msg_type_number_t thread_count = 0;
    if (task_threads(mach_task_self(), &list, &thread_count) != KERN_SUCCESS) return 0;
    thread_act_t self = mach_thread_self();
    int held = 0;
    for (mach_msg_type_number_t i = 0; i < thread_count && held < THREADS_MOST; i++)
    {
        if (list[i] == self) { mach_port_deallocate(mach_task_self(), list[i]); continue; }
        if (thread_suspend(list[i]) != KERN_SUCCESS) { mach_port_deallocate(mach_task_self(), list[i]); continue; }
        threads_held[held++] = list[i];
    }
    mach_port_deallocate(mach_task_self(), self);
    vm_deallocate(mach_task_self(), (vm_address_t)list, thread_count * sizeof(thread_act_t));

    /* Each thread's registers, its stack, and memory around what its registers point at. */
    int states_count = 0;
    for (int i = 0; i < held; i++)
    {
        state_t s;
        mach_msg_type_number_t count = STATE_COUNT;
        if (thread_get_state(threads_held[i], STATE_FLAVOR, (thread_state_t)&s, &count) != KERN_SUCCESS) continue;
        thread_identifier_info_data_t ident;
        mach_msg_type_number_t ident_count = THREAD_IDENTIFIER_INFO_COUNT;
        if (crashed_state && thread_info(threads_held[i], THREAD_IDENTIFIER_INFO, (thread_info_t)&ident, &ident_count) == KERN_SUCCESS
            && ident.thread_id == crashed_thread)
        {
            /* the crashed thread first: lldb selects the first thread of a core */
            memcpy(&s, crashed_state, sizeof s);
            if (states_count) { states[states_count] = states[0]; states[0] = s; states_count++; }
            else states[states_count++] = s;
        }
        else states[states_count++] = s;
        uint64_t sp = STATE_SP(s), start, end;
        uint32_t prot;
        if (region_of(sp, &start, &end, &prot)) add_range(sp > start + 512 ? sp - 512 : start, end - sp > STACK_MOST ? sp + STACK_MOST : end, prot);
#if defined(__aarch64__)
        for (int r = 0; r < 29; r++) add_around(s.__x[r], 512, 512);
        add_around((uint64_t)arm_thread_state64_get_pc(s), 256, 256);
        add_around((uint64_t)arm_thread_state64_get_lr(s), 256, 256);
#else
        const uint64_t general[] = { s.__rax, s.__rbx, s.__rcx, s.__rdx, s.__rdi, s.__rsi, s.__rbp, s.__r8, s.__r9, s.__r10, s.__r11, s.__r12, s.__r13, s.__r14, s.__r15 };
        for (size_t r = 0; r < sizeof general / sizeof general[0]; r++) add_around(general[r], 512, 512);
        add_around(s.__rip, 256, 256);
#endif
    }

    /* dyld's record of the images, each image's header, and the note lldb reads them from. */
    struct task_dyld_info dyld;
    mach_msg_type_number_t dyld_count = TASK_DYLD_INFO_COUNT;
    int images = 0;
    size_t paths_used = 0;
    uint32_t segments_used = 0;
    if (task_info(mach_task_self(), TASK_DYLD_INFO, (task_info_t)&dyld, &dyld_count) == KERN_SUCCESS && dyld.all_image_info_addr)
    {
        add_around(dyld.all_image_info_addr, 0, dyld.all_image_info_size ? dyld.all_image_info_size : 4096);
        const struct dyld_all_image_infos *all = (const struct dyld_all_image_infos *)(uintptr_t)dyld.all_image_info_addr;
        add_around((uint64_t)(uintptr_t)all->infoArray, 0, (uint64_t)all->infoArrayCount * sizeof(struct dyld_image_info));
        add_around((uint64_t)(uintptr_t)all->dyldImageLoadAddress, 0, 16384);
        for (uint32_t i = 0, n = _dyld_image_count(); i < n && images < IMAGES_MOST; i++)
        {
            const struct mach_header *h = _dyld_get_image_header(i);
            const char *name = _dyld_get_image_name(i);
            if (!h || !name) continue;
            add_around((uint64_t)(uintptr_t)h, 0, 16384);
            size_t length = strlen(name) + 1;
            if (paths_used + length > sizeof paths) break;
            memcpy(paths + paths_used, name, length);
            entries[images].filepath_offset = paths_used;   /* made absolute below */
            uuid_of((const struct mach_header_64 *)h, entries[images].uuid);
            entries[images].load_address = (uint64_t)(uintptr_t)h;
            entries[images].seg_addrs_offset = segments_used;   /* an index, made an offset below */
            entries[images].segment_count = segments_of((uint64_t)(uintptr_t)h, segments_used);
            segments_used += entries[images].segment_count;
            entries[images].unused = 0;
            paths_used += length;
            images++;
        }
    }

    /* --crash-dumps full: all writable memory (the heaps). */
    if (heap)
    {
        mach_vm_address_t address = 0;
        for (;;)
        {
            mach_vm_size_t size = 0;
            vm_region_basic_info_data_64_t info;
            mach_msg_type_number_t count = VM_REGION_BASIC_INFO_COUNT_64;
            mach_port_t object = MACH_PORT_NULL;
            if (mach_vm_region(mach_task_self(), &address, &size, VM_REGION_BASIC_INFO_64, (vm_region_info_t)&info, &count, &object) != KERN_SUCCESS) break;
            if ((info.protection & (VM_PROT_READ | VM_PROT_WRITE)) == (VM_PROT_READ | VM_PROT_WRITE) && size < (4ull << 30)) add_range(address, address + size, (uint32_t)info.protection);
            address += size;
        }
    }
    merge_ranges();

    /* The layout: header, the note, threads, segments; then the note's data and the memory. */
    uint32_t thread_cmd = (uint32_t)(sizeof(struct thread_command) + 2 * sizeof(uint32_t) + sizeof(state_t));
    uint32_t commands = (uint32_t)(1 + states_count + range_count);
    uint64_t sizeofcmds = sizeof(struct note_command) + (uint64_t)states_count * thread_cmd + (uint64_t)range_count * sizeof(struct segment_command_64);
    uint64_t note_at = sizeof(struct mach_header_64) + sizeofcmds;
    uint64_t entries_at = note_at + sizeof(image_infos_header_t);
    uint64_t segments_at = entries_at + (uint64_t)images * sizeof(image_entry_t);
    uint64_t paths_at = segments_at + (uint64_t)segments_used * sizeof(segment_vmaddr_t);
    uint64_t note_size = paths_at + paths_used - note_at;
    uint64_t data_at = (note_at + note_size + 16383) & ~(uint64_t)16383;
    for (int i = 0; i < images; i++)
    {
        entries[i].filepath_offset += paths_at;
        entries[i].seg_addrs_offset = segments_at + entries[i].seg_addrs_offset * sizeof(segment_vmaddr_t);
    }

    uint64_t written = 0;
    int ok = 1;
    struct mach_header_64 header = { MH_MAGIC_64, CORE_CPU, CORE_SUBTYPE, MH_CORE, commands, (uint32_t)sizeofcmds, 0, 0 };
    ok = ok && put_all(fd, &header, sizeof header);
    struct note_command note;
    memset(&note, 0, sizeof note);
    note.cmd = LC_NOTE;
    note.cmdsize = sizeof note;
    memcpy(note.data_owner, "all image infos", 15);
    note.offset = note_at;
    note.size = note_size;
    ok = ok && put_all(fd, &note, sizeof note);
    for (int i = 0; i < states_count && ok; i++)
    {
        struct thread_command t = { LC_THREAD, thread_cmd };
        uint32_t flavor[2] = { STATE_FLAVOR, STATE_COUNT };
        ok = put_all(fd, &t, sizeof t) && put_all(fd, flavor, sizeof flavor) && put_all(fd, &states[i], sizeof states[i]);
    }
    uint64_t at = data_at;
    for (int i = 0; i < range_count && ok; i++)
    {
        struct segment_command_64 s;
        memset(&s, 0, sizeof s);
        s.cmd = LC_SEGMENT_64;
        s.cmdsize = sizeof s;
        s.vmaddr = ranges[i].start;
        s.vmsize = ranges[i].end - ranges[i].start;
        s.fileoff = at;
        s.filesize = s.vmsize;
        s.maxprot = s.initprot = (vm_prot_t)ranges[i].prot;
        at += s.filesize;
        ok = put_all(fd, &s, sizeof s);
    }
    image_infos_header_t infos = { 1, (uint32_t)images, entries_at, (uint32_t)sizeof(image_entry_t), 0 };
    ok = ok && put_all(fd, &infos, sizeof infos) && put_all(fd, entries, (size_t)images * sizeof(image_entry_t))
         && put_all(fd, segments, (size_t)segments_used * sizeof(segment_vmaddr_t)) && put_all(fd, paths, paths_used);
    memset(buffer, 0, sizeof buffer);
    for (uint64_t pad = data_at - (note_at + note_size); pad && ok; )
    {
        size_t n = pad < sizeof buffer ? (size_t)pad : sizeof buffer;
        ok = put_all(fd, buffer, n);
        pad -= n;
    }
    for (int i = 0; i < range_count && ok; i++)
        for (uint64_t a = ranges[i].start; a < ranges[i].end && ok; a += sizeof buffer)
        {
            size_t n = ranges[i].end - a < sizeof buffer ? (size_t)(ranges[i].end - a) : sizeof buffer;
            if (read_own(a, buffer, n) != n) memset(buffer, 0, n);   /* unreadable: zeros */
            ok = put_all(fd, buffer, n);
        }
    if (ok) written = at;
    for (int i = 0; i < held; i++)
    {
        thread_resume(threads_held[i]);
        mach_port_deallocate(mach_task_self(), threads_held[i]);
    }
    return written;
}

#else

uint64_t crash_core_write(int fd, uint64_t crashed_thread, const void *crashed_state, int heap)
{
    (void)fd; (void)crashed_thread; (void)crashed_state; (void)heap;
    return 0;   /* arm64 and x86_64 only */
}

#endif
