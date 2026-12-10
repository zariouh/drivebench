#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <strsafe.h>
#include <wchar.h>

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR command, int show)
{
    LARGE_INTEGER entry;
    BOOL hasEntry = QueryPerformanceCounter(&entry);
    WCHAR image[32768];
    WCHAR directory[32768];
    WCHAR receiver[32768];
    STARTUPINFOW startup = { sizeof(startup) };
    PROCESS_INFORMATION child = { 0 };

    UNREFERENCED_PARAMETER(instance);
    UNREFERENCED_PARAMETER(previous);
    UNREFERENCED_PARAMETER(command);
    UNREFERENCED_PARAMETER(show);

    DWORD length = GetModuleFileNameW(NULL, image, ARRAYSIZE(image));
    if (length == 0 || length >= ARRAYSIZE(image)) goto failed;
    WCHAR *separator = wcsrchr(image, L'\\');
    if (separator == NULL) goto failed;
    *separator = L'\0';

    if (FAILED(StringCchPrintfW(directory, ARRAYSIZE(directory), L"%ls\\app", image)) ||
        FAILED(StringCchPrintfW(receiver, ARRAYSIZE(receiver), L"%ls\\DriveBench.Receiver.exe", directory)))
        goto failed;

    // This launcher owns only its process environment. Use the Receiver runtimeconfig.
    SetEnvironmentVariableW(L"DOTNET_TieredCompilation", NULL);
    SetEnvironmentVariableW(L"COMPlus_TieredCompilation", NULL);
    WCHAR timestamp[32];
    if (hasEntry && SUCCEEDED(StringCchPrintfW(timestamp, ARRAYSIZE(timestamp), L"%lld", entry.QuadPart)))
        SetEnvironmentVariableW(L"DRIVEBENCH_LAUNCH_QPC", timestamp);
    else
        SetEnvironmentVariableW(L"DRIVEBENCH_LAUNCH_QPC", NULL);
    if (!CreateProcessW(receiver, NULL, NULL, NULL, FALSE, 0, NULL, directory, &startup, &child))
        goto failed;

    CloseHandle(child.hThread);
    CloseHandle(child.hProcess);
    return 0;

failed:
    MessageBoxW(NULL, L"DriveBench could not start. Extract the complete Windows ZIP and open DriveBench.exe from the extracted folder.",
        L"DriveBench", MB_OK | MB_ICONERROR);
    return 1;
}
