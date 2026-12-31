using System.Runtime.InteropServices;
using System.Text;
using DeviceMaster.Core.Devices;
using Microsoft.Win32;

namespace DeviceMaster.Devices.Elgato;

/// <summary>
/// Dims the Elgato Wave Neo's light (#76). The Neo's audio interface belongs to Elgato's USB audio
/// driver, so the request goes through that driver's own API DLL (installed with Wave Link), as
/// Wave Link does. Only the two audio-class requests captured from Wave Link are ever sent:
/// GET_MEM and SET_MEM on entity 0x33. Nothing else from the DLL is bound: its vendor-request and
/// firmware functions can put the mic into firmware-update mode.
/// </summary>
public sealed class WaveNeoController : IDisposable
{
    public static readonly UsbId WaveNeoId = new(0x0FD9, 0x0098);
    private const string ApiDll = "ElgatoUsbAudioapi_x64.dll";
    private const uint ApiMajor = 5;
    private const uint TimeoutMs = 500;

    // the driver's ASIO COM server lives next to its API DLL
    private const string AsioServerKey = @"SOFTWARE\Classes\CLSID\{DF97FA2F-F5C8-4F45-BC38-D4316CB5C5DC}\InprocServer32";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint OpenByIndex(uint index, out uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint CloseHandle(uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate uint InstanceId(uint handle, StringBuilder buffer, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint ControlRequest(uint handle, byte entity, byte request, byte selector, byte channel,
        byte[] data, uint length, out uint transferred, uint timeoutMs);

    private readonly nint _library;
    private readonly uint _handle;
    private readonly CloseHandle _close;
    private readonly ControlRequest _get;
    private readonly ControlRequest _set;
    private readonly object _io = new();
    private bool _disposed;

    private WaveNeoController(nint library, uint handle, CloseHandle close, ControlRequest get, ControlRequest set)
    {
        _library = library;
        _handle = handle;
        _close = close;
        _get = get;
        _set = set;
    }

    public string Name => "Elgato Wave Neo";

    /// <summary>Opens the first Wave Neo the Elgato driver reports, or null when there is none
    /// (no Wave Link driver, no Neo plugged in, or the registry doesn't allow writes to it).</summary>
    public static WaveNeoController? TryOpen()
    {
        if (!OperatingSystem.IsWindows() || !KnownDeviceRegistry.IsWriteAllowed(WaveNeoId)
            || FindApiDll() is not { } path || !NativeLibrary.TryLoad(path, out var library))
        {
            return null;
        }

        try
        {
            var version = Bind<NoArgs>(library, "TUSBAUDIO_GetApiVersion")();
            if (version >> 16 != ApiMajor)
            {
                throw new InvalidOperationException($"Elgato driver API {version >> 16}.{version & 0xFFFF}; expected {ApiMajor}.x");
            }

            var enumerate = Bind<NoArgs>(library, "TUSBAUDIO_EnumerateDevices");
            var count = Bind<NoArgs>(library, "TUSBAUDIO_GetDeviceCount");
            var open = Bind<OpenByIndex>(library, "TUSBAUDIO_OpenDeviceByIndex");
            var close = Bind<CloseHandle>(library, "TUSBAUDIO_CloseDevice");
            var instance = Bind<InstanceId>(library, "TUSBAUDIO_GetDeviceInstanceIdString");
            var get = Bind<ControlRequest>(library, "TUSBAUDIO_AudioControlRequestGet");
            var set = Bind<ControlRequest>(library, "TUSBAUDIO_AudioControlRequestSet");

            Check("enumerate devices", enumerate());
            var total = count();
            for (uint i = 0; i < total; i++)
            {
                if (open(i, out var handle) != 0)
                {
                    continue;
                }

                var id = new StringBuilder(512);
                if (instance(handle, id, (uint)id.Capacity) == 0 && ParseUsbId(id.ToString()) == WaveNeoId)
                {
                    return new WaveNeoController(library, handle, close, get, set);
                }

                close(handle);
            }
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }

        NativeLibrary.Free(library);
        return null;
    }

    /// <summary>The light's level now, 0..255.</summary>
    public byte ReadLevel()
    {
        lock (_io)
        {
            return WaveNeoLight.Level(ReadBlock());
        }
    }

    /// <summary>Sets the light to <paramref name="level"/> (0 = off). Reads the block first and changes
    /// only the two LED bytes; writes nothing when the light is already there. Returns whether it wrote.</summary>
    public bool SetLevel(byte level)
    {
        lock (_io)
        {
            var block = ReadBlock();
            if (block[WaveNeoLight.LedByteA] == level && block[WaveNeoLight.LedByteB] == level)
            {
                return false;
            }

            var updated = WaveNeoLight.WithLevel(block, level);
            Check("write the Wave Neo settings", _set(_handle, WaveNeoLight.Entity, WaveNeoLight.SetMem, 0, 0,
                updated, (uint)updated.Length, out var sent, TimeoutMs));
            if (sent != WaveNeoLight.BlockLength)
            {
                throw new InvalidOperationException($"Wave Neo took {sent} of {WaveNeoLight.BlockLength} bytes.");
            }

            return true;
        }
    }

    private byte[] ReadBlock()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var block = new byte[WaveNeoLight.BlockLength];
        Check("read the Wave Neo settings", _get(_handle, WaveNeoLight.Entity, WaveNeoLight.GetMem, 0, 0,
            block, (uint)block.Length, out var got, TimeoutMs));
        if (got != WaveNeoLight.BlockLength || !WaveNeoLight.IsValid(block))
        {
            throw new InvalidOperationException($"Unexpected Wave Neo settings block ({got} bytes).");
        }

        return block;
    }

    /// <summary>The VID:PID in a driver instance id such as <c>USB\VID_0FD9&amp;PID_0098\…</c>.</summary>
    public static UsbId? ParseUsbId(string instanceId)
    {
        var upper = instanceId.ToUpperInvariant();
        var v = upper.IndexOf("VID_", StringComparison.Ordinal);
        var p = upper.IndexOf("PID_", StringComparison.Ordinal);
        if (v < 0 || p < 0 || v + 8 > upper.Length || p + 8 > upper.Length
            || !ushort.TryParse(upper.AsSpan(v + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out var vid)
            || !ushort.TryParse(upper.AsSpan(p + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out var pid))
        {
            return null;
        }

        return new UsbId(vid, pid);
    }

    private static string? FindApiDll()
    {
        var candidates = new List<string>();
        try
        {
            if (Registry.LocalMachine.OpenSubKey(AsioServerKey)?.GetValue(null) is string asio
                && Path.GetDirectoryName(asio) is { } dir)
            {
                candidates.Add(Path.Combine(dir, ApiDll));
            }
        }
        catch
        {
            // no Wave Link driver registered
        }

        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Elgato", "WaveLinkDriver", "DriverSetup", "drivers", ApiDll));
        return candidates.FirstOrDefault(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\", StringComparison.Ordinal) && File.Exists(p));
    }

    private static T Bind<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private static void Check(string what, uint status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"Could not {what} (Elgato status 0x{status:X8}).");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _close(_handle);
        NativeLibrary.Free(_library);
    }
}
