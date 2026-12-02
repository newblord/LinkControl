using LinkControl.Core.Devices.Link;
using LinkControl.Core.Engine;
using LinkControl.Core.Hid;
using LinkControl.Core.Profiles;

namespace LinkControl.Tests;

public class ConflictTests
{
    [Fact]
    public void Corsair_software_is_recognised_by_process_name()
    {
        var found = ConflictingSoftware.Match(["explorer", "iCUE", "Corsair.Service", "CorsairService", "steam", "openrgb"]);
        Assert.Equal(["iCUE", "Corsair Service", "OpenRGB"], found);   // case-insensitive, each named once
        Assert.Empty(ConflictingSoftware.Match(["explorer", "CorsairCpuIdService"]));   // CPU-ID service doesn't touch devices
    }

    [Fact]
    public void Engine_leaves_the_hardware_alone_while_icue_runs_and_reconnects_after()
    {
        using var engine = new ControlEngine(Defaults.BuiltIn().First(), new AppSettings(), demo: true);
        var running = new List<string> { "iCUE" };
        engine.ConflictCheck = () => running.ToList();

        EngineSnapshot? paused = null, resumed = null;
        using var gotPaused = new ManualResetEventSlim();
        using var gotResumed = new ManualResetEventSlim();
        engine.Updated += s =>
        {
            if (s.Paused) { paused ??= s; gotPaused.Set(); }
            else if (paused is not null && s.HubConnected) { resumed = s; gotResumed.Set(); }
        };
        engine.Start();
        Assert.True(gotPaused.Wait(TimeSpan.FromSeconds(10)), "no paused snapshot");
        Assert.False(paused!.HubConnected);
        Assert.Null(paused.Psu);
        Assert.Empty(paused.Controllers);
        Assert.Equal(["iCUE"], paused.ConflictingSoftware!);

        running.Clear();   // iCUE closed
        Assert.True(gotResumed.Wait(TimeSpan.FromSeconds(15)), "didn't reconnect after iCUE closed");
        Assert.False(resumed!.Paused);
    }

    [Fact]
    public void Hub_that_refuses_software_control_gets_no_further_commands()
    {
        var hid = new RefusingHub();
        using var hub = new LinkHub(hid);
        var ex = Assert.Throws<HubRefusedException>(hub.Open);
        Assert.Equal(7, ex.Status);
        // Firmware, mode query, then the mode change it refused; nothing after that, not even "hardware mode" on dispose.
        hub.Dispose();
        Assert.Equal(3, hid.Sent.Count);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x02 }, hid.Sent[2][2..6]);
    }

    [Fact]
    public void Hub_already_under_another_programs_control_is_left_alone()
    {
        var hid = new RefusingHub { CurrentMode = 2, RefuseModeChange = false };
        using var hub = new LinkHub(hid);
        Assert.Throws<HubControlledElsewhereException>(hub.Open);
        hub.Dispose();
        Assert.Equal(2, hid.Sent.Count);                                       // firmware and mode query only
        Assert.DoesNotContain(hid.Sent, m => m[2] == 0x01);                     // never tried to change its mode
    }

    [Fact]
    public void Hub_left_in_software_mode_can_be_taken_over_when_allowed()
    {
        var hid = new RefusingHub { CurrentMode = 2, RefuseModeChange = false };
        using var hub = new LinkHub(hid) { TakeOver = true };
        hub.Open();
        Assert.Contains(hid.Sent, m => m[2..6].SequenceEqual(new byte[] { 0x01, 0x03, 0x00, 0x02 }));
    }

    [Fact]
    public void Open_elsewhere_check_sees_another_handle()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.GetTempFileName();
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Assert.True(DeviceUse.OpenElsewhere(path));                     // someone else has it open
            Assert.False(DeviceUse.OpenElsewhere(path));                        // nobody does
        }
        finally { File.Delete(path); }
    }

    /// <summary>Answers the firmware and mode queries; rejects the switch to software control with status 7 unless told not to.</summary>
    private sealed class RefusingHub : IHidTransport
    {
        private byte[] _reply = new byte[64];
        public byte CurrentMode { get; init; } = 1;
        public bool RefuseModeChange { get; init; } = true;
        public List<byte[]> Sent { get; } = [];
        public int OutputLength => 512;
        public void DrainInput() { }
        public void Dispose() { }
        public byte[] Read() => _reply;

        public void Write(ReadOnlySpan<byte> m)
        {
            Sent.Add(m.ToArray());
            var r = new byte[64];
            r[2] = m[2];
            if (m[2] == 0x02 && m[3] == 0x13) (r[4], r[5], r[6], r[7]) = (4, 1, 0x90, 0x02);   // firmware 4.1.656
            if (m[2] == 0x02 && m[3] == 0x03) r[4] = CurrentMode;                               // operating mode
            if (m[2] == 0x01 && RefuseModeChange) r[3] = 0x07;                                  // mode change: hardware error
            _reply = r;
        }
    }
}
