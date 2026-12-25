using System.Net;
using System.Runtime.InteropServices;

namespace Slop.Core.Ollama;

/// <summary>Finds which process listens on a local TCP port.</summary>
internal static class PortOwner
{
    public const int NotFound = 0;

    private const int IPv4 = 2;
    private const int OwnerPidListener = 3;
    private const uint Success = 0;

    public static int FindProcessId(int port)
    {
        var size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, IPv4, OwnerPidListener, 0);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, IPv4, OwnerPidListener, 0) != Success)
            {
                return NotFound;
            }

            var count = Marshal.ReadInt32(buffer);
            var rowSize = Marshal.SizeOf<TcpRow>();
            for (var index = 0; index < count; index++)
            {
                var row = Marshal.PtrToStructure<TcpRow>(buffer + sizeof(int) + (index * rowSize));
                var rowPort = (ushort)IPAddress.NetworkToHostOrder((short)row.LocalPort);
                if (rowPort == port)
                {
                    return (int)row.ProcessId;
                }
            }

            return NotFound;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow
    {
        public uint State;
        public uint LocalAddress;
        public uint LocalPort;
        public uint RemoteAddress;
        public uint RemotePort;
        public uint ProcessId;
    }
}
