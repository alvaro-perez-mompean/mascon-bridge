using System.Diagnostics;
using HIDMaestro;

namespace MasconBridge;

/// <summary>Wraps the virtual HID device created through HIDMaestro.</summary>
public sealed class VirtualMascon : IDisposable
{
    // One virtual mascon per machine. RecoverOrphans treats every pending name
    // record as left behind by a dead process, so a second copy starting up would
    // put back the names the first one is still using. Global, because those
    // records live in HKLM and are shared by every session.
    private const string InstanceName = @"Global\mascon-bridge.virtual-mascon";

    private readonly EventWaitHandle _instance;
    private readonly HMContext _ctx;
    private readonly HMController _ctrl;
    private readonly ushort _vid;
    private readonly ushort _pid;

    public VirtualMascon(ushort vid, ushort pid, string product)
    {
        // An event rather than a Mutex: a Mutex belongs to the thread that took it,
        // and the bridge is not always created and disposed on the same thread.
        // Whoever creates the name owns it; Windows drops it when the process exits,
        // however it exits.
        _instance = new EventWaitHandle(false, EventResetMode.ManualReset, InstanceName,
            out bool createdNew);
        if (!createdNew)
        {
            _instance.Dispose();
            throw new InvalidOperationException(Strings.ErrorAlreadyRunning);
        }

        _vid = vid;
        _pid = pid;

        try
        {
            // A run that was killed never got to put the joystick names back. Doing
            // it now, before a new override is taken, is what makes that safe.
            NameCall(HMOemNameOverride.RecoverOrphans);

            _ctx = new HMContext();
            _ctx.LoadDefaultProfiles();

            // Installs and signs the UMDF2 driver on first use. Needs administrator
            // rights, but no reboot and no Windows test signing mode.
            _ctx.InstallDriver();

            var profile = new HMProfileBuilder()
                .Id("mascon-bridge")
                .Name("mascon-bridge")
                .Vendor("mascon-bridge")
                .Vid(vid)
                .Pid(pid)
                .ProductString(product)
                .Type("other")
                .Connection("usb")
                .DescriptorHex(Zuiki.DescriptorHex)
                .InputReportSize(Zuiki.InputReportSize)
                .Build();

            _ctrl = _ctx.CreateController(profile);

            // The name Windows shows lives in three registry keys, not in the device:
            // two in HKLM (DirectInput and the Game Controllers panel) and a per user
            // copy in HKCU that the panel prefers and that goes stale. HIDMaestro
            // writes all three, keeps what was there before, and Dispose puts it
            // back -- so a real mascon with the same ids gets its own name again
            // once the bridge stops.
            NameCall(() => HMOemNameOverride.Set(vid, pid, product));
        }
        catch
        {
            _ctx?.Dispose();
            _instance.Dispose();
            throw;
        }
    }

    public void Submit(byte[] report) => _ctrl.SubmitRawReport(report);

    public void Dispose()
    {
        NameCall(() => HMOemNameOverride.Clear(_vid, _pid));
        _ctrl.Dispose();
        _ctx.Dispose();
        _instance.Dispose();
    }

    /// <summary>
    /// The name is what a window shows, not what the game reads: it pairs by vendor
    /// and product id. Failing to set it is no reason to refuse to drive a train.
    /// </summary>
    private static void NameCall(Action call)
    {
        try { call(); }
        catch (Exception ex) { Debug.WriteLine($"joystick name: {ex}"); }
    }

    private static void NameCall(Func<int> call) => NameCall(() => { call(); });
}
