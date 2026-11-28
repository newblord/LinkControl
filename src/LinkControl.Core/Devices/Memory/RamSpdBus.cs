using RAMSPDToolkit.I2CSMBus;

namespace LinkControl.Core.Devices.Memory;

/// <summary>
/// SMBus access through RAMSPDToolkit (bundled with LibreHardwareMonitor), which LibreHardwareMonitor sets up over the
/// PawnIO driver when it reads DIMM temperatures. Only valid while the sensors are open.
/// </summary>
public sealed class RamSpdBus(SMBusInterface bus) : ISmBus
{
    public string Name { get; } = $"{bus.DeviceName}{bus.PortID}";
    public int ReadByteData(byte address, byte command) => bus.i2c_smbus_read_byte_data(address, command);
    public int WriteByteData(byte address, byte command, byte value) => bus.i2c_smbus_write_byte_data(address, command, value);
    public int WriteBlockData(byte address, byte command, byte[] data) => bus.i2c_smbus_write_block_data(address, command, (byte)data.Length, data);
    public int WriteWordData(byte address, byte command, ushort value) => bus.i2c_smbus_write_word_data(address, command, value);

    /// <summary>SMBus interfaces registered by LibreHardwareMonitor (empty without PawnIO or memory sensors).</summary>
    public static IEnumerable<RamSpdBus> Registered()
    {
        IReadOnlyList<SMBusInterface> buses;
        try { buses = SMBusManager.RegisteredSMBuses; }
        catch { yield break; }
        foreach (var b in buses) yield return new RamSpdBus(b);
    }
}
