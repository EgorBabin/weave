using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Weave.Core.Discovery;

/// <summary>
/// Advertises <c>_weave._tcp</c> through the built-in Windows DNS-SD API (dnsapi.dll, Windows 10 1809+).
/// That way we share the system mDNS responder instead of binding UDP 5353 ourselves.
/// Re-registers when the PC's addresses change.
/// </summary>
public sealed class MdnsAdvertiser : IDisposable
{
    public const string ServiceType = "_weave._tcp";
    private const uint DnsRequestPending = 9506;

    private readonly string _instanceName;
    private readonly string _hostName;
    private readonly ushort _port;
    private readonly Dictionary<string, string> _txt;
    private readonly Func<IReadOnlyList<string>> _addresses;
    private readonly RegisterCompleteCallback _callback;
    private readonly Lock _lock = new();

    private IntPtr _instance;
    private IntPtr _requestMem;
    private string? _registeredIp;
    private bool _disposed;

    public MdnsAdvertiser(string instanceName, string hostId, int port, Dictionary<string, string> txt,
        Func<IReadOnlyList<string>> addresses)
    {
        _instanceName = instanceName.Replace('.', ' ').Trim();
        _hostName = $"weave-{hostId[..8]}.local";
        _port = (ushort)port;
        _txt = txt;
        _addresses = addresses;
        _callback = OnRegisterComplete;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    public void Start() => Refresh();

    private void OnAddressChanged(object? sender, EventArgs e)
    {
        // Debounce bursts of address-change events.
        Task.Delay(1500).ContinueWith(_ => Refresh());
    }

    private void Refresh()
    {
        lock (_lock)
        {
            if (_disposed) return;
            var ip = _addresses().FirstOrDefault();
            if (ip == _registeredIp && _instance != IntPtr.Zero) return;
            Unregister();
            if (ip is null)
            {
                Log.Warn("mDNS: no LAN address, not advertising");
                return;
            }
            Register(IPAddress.Parse(ip));
            _registeredIp = ip;
        }
    }

    private void Register(IPAddress ip)
    {
        var ip4 = BitConverter.ToUInt32(ip.GetAddressBytes(), 0); // network byte order in memory
        var ip4Ptr = Marshal.AllocHGlobal(sizeof(uint));
        try
        {
            Marshal.WriteInt32(ip4Ptr, unchecked((int)ip4));
            var keys = _txt.Keys.ToArray();
            var values = keys.Select(k => _txt[k]).ToArray();
            _instance = DnsServiceConstructInstance(
                $"{_instanceName}.{ServiceType}.local", _hostName, ip4Ptr, IntPtr.Zero,
                _port, 0, 0, (uint)keys.Length, keys, values);
        }
        finally
        {
            Marshal.FreeHGlobal(ip4Ptr);
        }

        if (_instance == IntPtr.Zero)
        {
            Log.Error("mDNS: DnsServiceConstructInstance failed");
            return;
        }

        var req = new DnsServiceRegisterRequest
        {
            Version = 1, // DNS_QUERY_REQUEST_VERSION1
            InterfaceIndex = 0,
            pServiceInstance = _instance,
            pRegisterCompletionCallback = Marshal.GetFunctionPointerForDelegate(_callback),
        };
        _requestMem = Marshal.AllocHGlobal(Marshal.SizeOf<DnsServiceRegisterRequest>());
        Marshal.StructureToPtr(req, _requestMem, false);

        var status = DnsServiceRegister(_requestMem, IntPtr.Zero);
        if (status != DnsRequestPending)
            Log.Error($"mDNS: DnsServiceRegister returned {status}");
        else
            Log.Info($"mDNS: advertising '{_instanceName}' on {ip}:{_port}");
    }

    private void Unregister()
    {
        if (_requestMem != IntPtr.Zero)
        {
            DnsServiceDeRegister(_requestMem, IntPtr.Zero);
            Marshal.FreeHGlobal(_requestMem);
            _requestMem = IntPtr.Zero;
        }
        if (_instance != IntPtr.Zero)
        {
            DnsServiceFreeInstance(_instance);
            _instance = IntPtr.Zero;
        }
        _registeredIp = null;
    }

    private static void OnRegisterComplete(uint status, IntPtr context, IntPtr instance)
    {
        if (status != 0) Log.Warn($"mDNS: registration completed with status {status}");
        if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        lock (_lock)
        {
            _disposed = true;
            Unregister();
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void RegisterCompleteCallback(uint status, IntPtr context, IntPtr instance);

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsServiceRegisterRequest
    {
        public uint Version;
        public uint InterfaceIndex;
        public IntPtr pServiceInstance;
        public IntPtr pRegisterCompletionCallback;
        public IntPtr pQueryContext;
        public IntPtr hCredentials;
        public int unicastEnabled;
    }

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DnsServiceConstructInstance(
        string pServiceName, string pHostName, IntPtr pIp4, IntPtr pIp6, ushort wPort, ushort wPriority,
        ushort wWeight, uint dwPropertiesCount,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] keys,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] values);

    [DllImport("dnsapi.dll")]
    private static extern uint DnsServiceRegister(IntPtr pRequest, IntPtr pCancel);

    [DllImport("dnsapi.dll")]
    private static extern uint DnsServiceDeRegister(IntPtr pRequest, IntPtr pCancel);

    [DllImport("dnsapi.dll")]
    private static extern void DnsServiceFreeInstance(IntPtr pInstance);
}
