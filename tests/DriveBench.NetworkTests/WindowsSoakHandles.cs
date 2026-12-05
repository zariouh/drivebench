using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Native Windows x64 inspection of only the two processes owned by the test.
// No handle is duplicated, given a reference, or queried for object names.
internal static class WindowsSoakHandles
{
    private const int BufferBytes = 256 * 1024;
    private const int ProcessHandleInformation = 51;
    private const int ObjectTypesInformation = 3;
    private static readonly Lazy<Dictionary<int, string>> TypeNames = new(ReadTypeNames);

    internal static Dictionary<string, int> Count(Process process)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The handle audit requires a Windows x64 process");
        var result = new Dictionary<string, int>();
        nint buffer = Marshal.AllocHGlobal(BufferBytes);
        try
        {
            int status = NtQueryInformationProcess(process.SafeHandle, ProcessHandleInformation,
                buffer, BufferBytes, out int written);
            RequireSuccess(status, "process handle table");
            const int headerBytes = 16;
            const int entryBytes = 40;
            long handles = Marshal.ReadInt64(buffer);
            if (handles < 0 || written > BufferBytes || handles > (written - headerBytes) / entryBytes)
                throw new InvalidDataException("Unexpected Windows x64 handle table layout");
            var types = TypeNames.Value;
            for (int i = 0; i < handles; i++)
            {
                int index = Marshal.ReadInt32(buffer, headerBytes + i * entryBytes + 28);
                string type = types.GetValueOrDefault(index) ?? $"Type-{index}";
                result[type] = result.GetValueOrDefault(type) + 1;
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static Dictionary<int, string> ReadTypeNames()
    {
        nint buffer = Marshal.AllocHGlobal(BufferBytes);
        try
        {
            int status = NtQueryObject(0, ObjectTypesInformation, buffer, BufferBytes, out int written);
            RequireSuccess(status, "object type table");
            if (written < 8 || written > BufferBytes)
                throw new InvalidDataException("Unexpected Windows x64 type table size");
            int count = Marshal.ReadInt32(buffer);
            var names = new Dictionary<int, string>();
            int offset = 8;
            for (int i = 0; i < count; i++)
            {
                const int fixedBytes = 104;
                if (offset > written - fixedBytes)
                    throw new InvalidDataException("Unexpected Windows x64 type table entry");
                nint entry = buffer + offset;
                int length = (ushort)Marshal.ReadInt16(entry);
                int maximum = (ushort)Marshal.ReadInt16(entry, 2);
                nint name = Marshal.ReadIntPtr(entry, 8);
                int index = Marshal.ReadByte(entry, 90);
                if (length % 2 != 0 || length > maximum || name < entry + fixedBytes || name > buffer + written - maximum)
                    throw new InvalidDataException("Invalid Windows object type name");
                names.Add(index, Marshal.PtrToStringUni(name, length / 2)!);
                offset = ((int)(name - buffer) + maximum + 7) & ~7;
            }
            return names;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void RequireSuccess(int status, string operation)
    {
        if (status < 0) throw new IOException($"Windows {operation} query returned 0x{status:X8}");
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int information,
        nint output, int capacity, out int returned);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryObject(nint handle, int information, nint output,
        int capacity, out int returned);
}
