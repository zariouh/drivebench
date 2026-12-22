#if DB11
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

namespace DriveBench.Core;

// Process-lifetime, fixed-size sidecar. No mapped references or file-backed I/O.
// Callers claim distinct slots and publish a separate volatile commit marker.
internal sealed class DiagnosticBuffer<T> where T : unmanaged
{
    private readonly MemoryMappedViewAccessor? _view;
    private readonly T[]? _fallback;
    private static readonly int Size = Unsafe.SizeOf<T>();

    internal long MappedBytes => _view?.Capacity ?? 0;

    internal DiagnosticBuffer(int count)
    {
        try
        {
            long bytes = checked((long)count * Size);
            using var map = MemoryMappedFile.CreateNew(null, bytes);
            var view = map.CreateViewAccessor();
            // Fault in pages and exercise the actual typed write before activation.
            for (long offset=0; offset<bytes; offset+=Environment.SystemPageSize)
                view.Write(offset,(byte)0);
            _view = view;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _fallback = new T[count];
        }
        Put(0,default);
    }

    internal void Put(int index,T row)
    {
        if (_view != null) _view.Write((long)index * Size,ref row);
        else _fallback![index]=row;
    }

    internal T Get(int index)
    {
        if (_view == null) return _fallback![index];
        _view.Read((long)index * Size,out T row);
        return row;
    }
}
#endif
