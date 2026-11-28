namespace LinkControl.Core.Devices.Memory;

/// <summary>Demo / test SMBus with two Vengeance RGB DDR5 modules at 0x19 and 0x1B. Records block writes.</summary>
public sealed class SimulatedSmBus : ISmBus
{
    private readonly Dictionary<byte, int> _infoIndex = [];
    private readonly byte[] _info;

    public SimulatedSmBus(ushort pid = 0x0700, byte protocol = 4, bool blockWrites = true, params byte[] modules)
    {
        _blockWrites = blockWrites;
        Modules = modules.Length > 0 ? modules : [0x19, 0x1B];
        _info = new byte[32];
        (_info[0], _info[1], _info[2], _info[3]) = (0x1C, 0x1B, (byte)pid, (byte)(pid >> 8));
        (_info[8], _info[9], _info[10], _info[11]) = (1, 0, 0, 12);
        _info[28] = protocol;
    }

    private readonly bool _blockWrites;
    public byte[] Modules { get; }
    public List<(byte Address, byte Register, ushort Value)> Words { get; } = [];
    public string Name => "SIM0";
    public List<(byte Address, byte Register, byte[] Data)> Blocks { get; } = [];
    public List<(byte Address, byte Register, byte Value)> ByteWrites { get; } = [];

    public int ReadByteData(byte address, byte command)
    {
        if (!Modules.Contains(address)) return -1;
        return command switch
        {
            CorsairDramProtocol.RegId1 => 0x1B,
            CorsairDramProtocol.RegId2 => 0x04,
            CorsairDramProtocol.RegInfoData => _info[_infoIndex[address] = (_infoIndex.GetValueOrDefault(address, -1) + 1) % 32],
            CorsairDramProtocol.RegInfoCrc => CorsairDramProtocol.Crc8(_info),
            _ => 0,
        };
    }

    public int WriteByteData(byte address, byte command, byte value)
    {
        if (!Modules.Contains(address)) return -1;
        if (command == CorsairDramProtocol.RegInfoStart) _infoIndex[address] = -1;
        ByteWrites.Add((address, command, value));
        return 0;
    }

    public int WriteWordData(byte address, byte command, ushort value)
    {
        if (!Modules.Contains(address)) return -1;
        Words.Add((address, command, value));
        if (Words.Count > 400) Words.RemoveRange(0, 200);
        return 0;
    }

    public int WriteBlockData(byte address, byte command, byte[] data)
    {
        if (!Modules.Contains(address)) return -1;
        if (!_blockWrites) return unchecked((int)0x80070057);   // what PawnIO's PIIX4 module returns
        Blocks.Add((address, command, data));
        if (Blocks.Count > 200) Blocks.RemoveRange(0, 100);
        return 0;
    }
}
