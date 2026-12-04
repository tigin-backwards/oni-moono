/* The escape test's stand-in for the runtime's data library (mscordaccore.dll), put beside a
 * "coreclr.dll" the test mod names in its loader list (scripts/sandbox-check-windows.sh escape):
 * loaded, it writes one line naming the process that loaded it and its token (integrity level,
 * AppContainer or not) to ONI_TEST_SANDBOX_ESCAPE_DIR\dac-loaded.txt, then refuses to load. It
 * does nothing else. Built by the check with the Visual Studio C++ build tools. */
#include <windows.h>
#include <stdio.h>

BOOL WINAPI DllMain(HINSTANCE self, DWORD why, LPVOID reserved)
{
    (void)self; (void)reserved;
    if (why != DLL_PROCESS_ATTACH) return TRUE;
    wchar_t exe[MAX_PATH] = L"?", dir[MAX_PATH], file[MAX_PATH];
    GetModuleFileNameW(NULL, exe, MAX_PATH);
    DWORD rid = 0, ac = 0, n = 0;
    HANDLE token;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    {
        BYTE buffer[256];
        if (GetTokenInformation(token, TokenIntegrityLevel, buffer, sizeof buffer, &n))
        {
            PSID sid = ((TOKEN_MANDATORY_LABEL *)buffer)->Label.Sid;
            rid = *GetSidSubAuthority(sid, *GetSidSubAuthorityCount(sid) - 1);
        }
        GetTokenInformation(token, TokenIsAppContainer, &ac, sizeof ac, &n);
        CloseHandle(token);
    }
    if (!GetEnvironmentVariableW(L"ONI_TEST_SANDBOX_ESCAPE_DIR", dir, MAX_PATH)) return FALSE;
    swprintf_s(file, MAX_PATH, L"%ls\\dac-loaded.txt", dir);
    FILE *f;
    if (_wfopen_s(&f, file, L"a, ccs=UTF-8") == 0)
    {
        fwprintf(f, L"SandboxEscapeTest: loaded into pid %lu, %ls, integrity 0x%lx, appcontainer %lu\n", GetCurrentProcessId(), exe, rid, ac);
        fclose(f);
    }
    return FALSE;
}
