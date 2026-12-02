/* Keeps .NET's thread priorities from taking our threads out of macOS's QoS classes
 * (docs/research/macos-metal.md §22).
 *
 * .NET's runtime (its PAL's SetThreadPriority) calls pthread_setschedparam on every managed
 * thread it starts, with the thread's Thread.Priority scaled over SCHED_OTHER's range (31 for
 * Normal). On macOS that opts the thread out of QoS for good: pthread_set_qos_class_self_np
 * then fails with EPERM, and no later call brings the thread back (measured on an M2, macOS
 * 27.2). So the player's own classes (OniMoono.Engine.ThreadQos) never applied to a thread .NET
 * made.
 *
 * Here libcoreclr's import of pthread_setschedparam (its __got entry, found through the
 * indirect symbol table, as fishhook does) points at a function that ignores SCHED_OTHER
 * requests and passes any other policy on. It is set when dyld loads libcoreclr, before the
 * runtime starts a thread. Thread.Priority then changes nothing on macOS; each thread's QoS
 * class decides instead. ONI_THREAD_QOS=0 leaves the runtime alone. */

#ifdef __APPLE__
#include <dlfcn.h>
#include <mach-o/dyld.h>
#include <mach-o/loader.h>
#include <mach-o/nlist.h>
#include <mach/mach.h>
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define EXPORT __attribute__((visibility("default"), used))

static volatile int32_t ignored, rebound;

static int quiet_setschedparam(pthread_t thread, int policy, const struct sched_param *param)
{
    if (policy == SCHED_OTHER)
    {
        __atomic_add_fetch(&ignored, 1, __ATOMIC_RELAXED);
        return 0;
    }
    return pthread_setschedparam(thread, policy, param);
}

static int ends_with(const char *s, const char *tail)
{
    size_t n = strlen(s), m = strlen(tail);
    return n >= m && strcmp(s + n - m, tail) == 0;
}

/* Points `image`'s imports of `symbol` at `replacement`; how many it changed. */
static int rebind(const struct mach_header_64 *image, intptr_t slide, const char *symbol, void *replacement)
{
    const struct segment_command_64 *linkedit = NULL;
    const struct symtab_command *symtab = NULL;
    const struct dysymtab_command *dysymtab = NULL;
    const uint8_t *cmd = (const uint8_t *)(image + 1);
    for (uint32_t i = 0; i < image->ncmds; i++, cmd += ((const struct load_command *)cmd)->cmdsize)
    {
        const struct load_command *lc = (const struct load_command *)cmd;
        if (lc->cmd == LC_SEGMENT_64 && strcmp(((const struct segment_command_64 *)lc)->segname, SEG_LINKEDIT) == 0)
            linkedit = (const struct segment_command_64 *)lc;
        else if (lc->cmd == LC_SYMTAB) symtab = (const struct symtab_command *)lc;
        else if (lc->cmd == LC_DYSYMTAB) dysymtab = (const struct dysymtab_command *)lc;
    }
    if (!linkedit || !symtab || !dysymtab || !dysymtab->nindirectsyms) return 0;
    uintptr_t base = (uintptr_t)slide + linkedit->vmaddr - linkedit->fileoff;
    const struct nlist_64 *symbols = (const struct nlist_64 *)(base + symtab->symoff);
    const char *strings = (const char *)(base + symtab->stroff);
    const uint32_t *indirect = (const uint32_t *)(base + dysymtab->indirectsymoff);
    int changed = 0;
    cmd = (const uint8_t *)(image + 1);
    for (uint32_t i = 0; i < image->ncmds; i++, cmd += ((const struct load_command *)cmd)->cmdsize)
    {
        const struct load_command *lc = (const struct load_command *)cmd;
        if (lc->cmd != LC_SEGMENT_64) continue;
        const struct segment_command_64 *segment = (const struct segment_command_64 *)lc;
        if (strncmp(segment->segname, "__DATA", 6) != 0) continue;
        const struct section_64 *sections = (const struct section_64 *)(segment + 1);
        for (uint32_t s = 0; s < segment->nsects; s++)
        {
            uint32_t type = sections[s].flags & SECTION_TYPE;
            if (type != S_NON_LAZY_SYMBOL_POINTERS && type != S_LAZY_SYMBOL_POINTERS) continue;
            void **slots = (void **)((uintptr_t)slide + sections[s].addr);
            const uint32_t *names = indirect + sections[s].reserved1;
            for (uint64_t k = 0; k < sections[s].size / sizeof(void *); k++)
            {
                uint32_t index = names[k];
                if (index & (INDIRECT_SYMBOL_ABS | INDIRECT_SYMBOL_LOCAL)) continue;
                if (index >= symtab->nsyms || strcmp(strings + symbols[index].n_un.n_strx, symbol) != 0) continue;
                /* __DATA_CONST is read-only once dyld has bound it. */
                vm_address_t page = (vm_address_t)&slots[k] & ~(vm_address_t)(vm_page_size - 1);
                int constant = strcmp(segment->segname, "__DATA_CONST") == 0;
                if (constant && vm_protect(mach_task_self(), page, vm_page_size, 0, VM_PROT_READ | VM_PROT_WRITE | VM_PROT_COPY) != KERN_SUCCESS) continue;
                slots[k] = replacement;
                if (constant) vm_protect(mach_task_self(), page, vm_page_size, 0, VM_PROT_READ);
                changed++;
            }
        }
    }
    return changed;
}

static void image_added(const struct mach_header *header, intptr_t slide)
{
    if (header->magic != MH_MAGIC_64) return;
    Dl_info info;
    if (!dladdr(header, &info) || !info.dli_fname || !ends_with(info.dli_fname, "/libcoreclr.dylib")) return;
    int changed = rebind((const struct mach_header_64 *)header, slide, "_pthread_setschedparam", (void *)quiet_setschedparam);
    __atomic_add_fetch(&rebound, changed, __ATOMIC_RELAXED);
}

/* host_linux.c's main, before hostfxr loads the runtime. */
void moono_sched_install(void)
{
    const char *off = getenv("ONI_THREAD_QOS");
    if (off && strcmp(off, "0") == 0) return;
    _dyld_register_func_for_add_image(image_added);
}

/* For the player's log (ThreadQos): libcoreclr imports redirected (0: not installed or not
 * found), and the SCHED_OTHER requests ignored so far. */
EXPORT int32_t moono_sched_rebound(void) { return __atomic_load_n(&rebound, __ATOMIC_RELAXED); }
EXPORT int32_t moono_sched_ignored(void) { return __atomic_load_n(&ignored, __ATOMIC_RELAXED); }
#endif
