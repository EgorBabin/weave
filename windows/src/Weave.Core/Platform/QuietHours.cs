using System.Runtime.InteropServices;

namespace Weave.Core.Platform;

/// <summary>
/// Windows 11 "Do not disturb". There is no public API (see docs/PLAN.md), so this class is the single
/// place that touches undocumented internals:
/// <list type="bullet">
/// <item>read: WNF state WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED — what Windows actually applied;</item>
/// <item>write: the QuietHoursSettings COM server hosted by WpnUserService (no admin needed, verified on build 26300).</item>
/// </list>
/// If a Windows update removes either, <see cref="CanRead"/> / <see cref="CanWrite"/> turn false and Focus sync
/// degrades to "notify the user" instead of failing silently.
/// </summary>
public static class QuietHours
{
    private const ulong WnfQuietHoursActiveProfileChanged = 0x0D83063EA3BF1C75;
    private const string Unrestricted = "Microsoft.QuietHoursProfile.Unrestricted";
    private const string PriorityOnly = "Microsoft.QuietHoursProfile.PriorityOnly";
    private static readonly Guid ClsidQuietHoursSettings = new("F53321FA-34F8-4B7F-B9A3-361877CB94CF");

    public static bool CanRead => GetActive() is not null;
    public static bool CanWrite { get; private set; } = true;

    /// <summary>True if DND (priority-only or alarms-only) is active; null if the state can't be read.</summary>
    public static bool? GetActive()
    {
        var buffer = new byte[16];
        uint size = (uint)buffer.Length;
        var name = WnfQuietHoursActiveProfileChanged;
        int status;
        try { status = NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, buffer, ref size); }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return null; }
        if (status < 0 || size < 4) return null;
        return BitConverter.ToUInt32(buffer, 0) != 0; // 0 off, 1 priority only, 2 alarms only
    }

    /// <summary>Switches DND and waits (up to 3 s) until Windows reports it applied.</summary>
    public static async Task<bool> SetActiveAsync(bool active)
    {
        var ok = await RunSta(() =>
        {
            var type = Type.GetTypeFromCLSID(ClsidQuietHoursSettings, throwOnError: false);
            if (type is null) return false;
            object? com = null;
            try
            {
                com = Activator.CreateInstance(type);
                if (com is not IQuietHoursSettings settings) return false;
                return settings.put_UserSelectedProfile(active ? PriorityOnly : Unrestricted) >= 0;
            }
            catch (COMException e)
            {
                Log.Warn($"QuietHoursSettings failed: 0x{e.HResult:X8}");
                return false;
            }
            finally
            {
                if (com is not null) Marshal.ReleaseComObject(com);
            }
        });
        CanWrite = ok;
        if (!ok) return false;

        // The switch is applied asynchronously; confirm through WNF.
        for (var i = 0; i < 30; i++)
        {
            var now = GetActive();
            if (now is null || now == active) return true;
            await Task.Delay(100);
        }
        Log.Warn($"DND switch to {active} not confirmed within 3 s");
        return false;
    }

    private static Task<T> RunSta<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception e) { tcs.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    [ComImport, Guid("6BFF4732-81EC-4FFB-AE67-B6C1BC29631F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQuietHoursSettings
    {
        [PreserveSig] int get_UserSelectedProfile(out IntPtr profileId);
        [PreserveSig] int put_UserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] string profileId);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryWnfStateData(ref ulong stateName, IntPtr typeId, IntPtr explicitScope,
        out uint changeStamp, byte[] buffer, ref uint bufferSize);
}
