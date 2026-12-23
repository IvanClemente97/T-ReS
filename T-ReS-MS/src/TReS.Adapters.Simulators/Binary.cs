using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace TReS.Adapters.Simulators;

/// <summary>Little-endian readers for documented shared-memory layouts. All offsets are layout constants, never guessed at runtime.</summary>
internal static class Bin
{
    public static byte U8(ReadOnlySpan<byte> b, int o) => o >= 0 && o < b.Length ? b[o] : (byte)0;
    public static sbyte I8(ReadOnlySpan<byte> b, int o) => (sbyte)U8(b, o);
    public static short I16(ReadOnlySpan<byte> b, int o) => Has(b, o, 2) ? BinaryPrimitives.ReadInt16LittleEndian(b.Slice(o, 2)) : (short)0;
    public static ushort U16(ReadOnlySpan<byte> b, int o) => Has(b, o, 2) ? BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(o, 2)) : (ushort)0;
    public static int I32(ReadOnlySpan<byte> b, int o) => Has(b, o, 4) ? BinaryPrimitives.ReadInt32LittleEndian(b.Slice(o, 4)) : 0;
    public static uint U32(ReadOnlySpan<byte> b, int o) => Has(b, o, 4) ? BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(o, 4)) : 0;
    public static float F32(ReadOnlySpan<byte> b, int o) => BitConverter.Int32BitsToSingle(I32(b, o));
    public static double F64(ReadOnlySpan<byte> b, int o) => Has(b, o, 8) ? BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(b.Slice(o, 8))) : double.NaN;
    public static bool Has(ReadOnlySpan<byte> b, int o, int n) => o >= 0 && n >= 0 && o <= b.Length - n;

    public static string Ascii(ReadOnlySpan<byte> b, int o, int length)
    {
        if (!Has(b, o, length)) return string.Empty;
        var slice = b.Slice(o, length);
        var end = slice.IndexOf((byte)0);
        if (end >= 0) slice = slice[..end];
        return Encoding.UTF8.GetString(slice).Trim();
    }

    public static string Utf16(ReadOnlySpan<byte> b, int o, int wcharCount)
    {
        var bytes = wcharCount * 2;
        if (!Has(b, o, bytes)) return string.Empty;
        var slice = b.Slice(o, bytes);
        var text = Encoding.Unicode.GetString(slice);
        var end = text.IndexOf('\0');
        if (end >= 0) text = text[..end];
        return text.Trim();
    }

    public static double? Finite(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max ? value : null;

    public static TimeSpan? LapSeconds(double seconds) =>
        double.IsFinite(seconds) && seconds > 0 && seconds <= 3600 ? TimeSpan.FromSeconds(seconds) : null;

    public static TimeSpan? LapMilliseconds(double ms) =>
        double.IsFinite(ms) && ms > 0 && ms <= 3600000 ? TimeSpan.FromMilliseconds(ms) : null;

    public static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Read-only access to a named Windows shared-memory page created by a game.
/// It never creates the mapping: if the game is closed the page is absent and
/// the adapter reports "waiting" with the setup hint instead of inventing data.
/// </summary>
internal sealed class SharedMemoryPage : IDisposable
{
    private readonly string _name;
    private readonly int _size;
    private MemoryMappedFile? _map;
    private MemoryMappedViewAccessor? _view;

    public SharedMemoryPage(string name, int size)
    {
        _name = name;
        _size = size;
    }

    public string? LastError { get; private set; }
    public bool IsOpen => _view is not null;

    public bool TryRead(out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (!OperatingSystem.IsWindows())
        {
            LastError = "memoria compartida solo disponible en Windows";
            return false;
        }
        try
        {
            if (_view is null)
            {
                _map = MemoryMappedFile.OpenExisting(_name, MemoryMappedFileRights.Read);
                _view = _map.CreateViewAccessor(0, _size, MemoryMappedFileAccess.Read);
            }
            var buffer = new byte[_size];
            var read = _view.ReadArray(0, buffer, 0, buffer.Length);
            if (read < _size)
            {
                LastError = $"página {_name} más pequeña que el layout soportado ({read}/{_size} B)";
                Close();
                return false;
            }
            bytes = buffer;
            LastError = null;
            return true;
        }
        catch (FileNotFoundException)
        {
            LastError = $"página {_name} no presente (juego cerrado o telemetría desactivada)";
            Close();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
        {
            LastError = ex.Message;
            Close();
            return false;
        }
    }

    public void Close()
    {
        _view?.Dispose();
        _map?.Dispose();
        _view = null;
        _map = null;
    }

    public void Dispose() => Close();
}
