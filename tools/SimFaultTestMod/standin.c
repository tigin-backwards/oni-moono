/* A stand-in for a replacement SimDLL (Multithreaded Simulation's Rust SimDLL_RS.sim): loaded by
 * its mod with LoadLibrary from the mod's folder under a .sim name, it makes its own filter the
 * top-level one (as Klei's SimDLL does: a spin on the faulting thread for good), and a fault on
 * a thread of its own then shows whose filter runs. Built by build-standin.cmd against the API
 * set import libraries (mincore.lib), so its import is api-ms-win-core-errorhandling's. */
#include <windows.h>

static LONG WINAPI standin_filter(EXCEPTION_POINTERS *e)
{
    (void)e;
    for (;;) SwitchToThread();
}

static DWORD WINAPI fault(void *unused)
{
    (void)unused;
    *(volatile int *)16 = 1;
    return 0;
}

__declspec(dllexport) int standin_install(void)
{
    SetUnhandledExceptionFilter(standin_filter);
    return 1;
}

__declspec(dllexport) int standin_fault_thread(void)
{
    HANDLE thread = CreateThread(NULL, 0, fault, NULL, 0, NULL);
    if (thread) CloseHandle(thread);
    return thread != NULL;
}
