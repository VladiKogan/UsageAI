using System.Runtime.InteropServices;

namespace UsageAI.Services;

/// <summary>
/// Maps a process id to the TCP ports on which a connection to <c>127.0.0.1</c> reaches it, read
/// straight from the IP Helper API. The Antigravity probe needs this on every Gemini refresh, and
/// the obvious alternative — shelling out to <c>Get-NetTCPConnection</c> — costs well over a second
/// each time because PowerShell has to start and autoload NetTCPIP. This answers in well under a
/// millisecond.
/// <para>
/// The address matters as much as the port number. Every local request goes to <c>127.0.0.1</c>,
/// and a port number can be held by two processes at once on different addresses: one on
/// <c>[::1]</c> or on every address, another on <c>127.0.0.1</c> itself. A token for the first
/// would then be handed to the second. So a port counts only when the process listens on
/// <c>127.0.0.1</c>, or on every IPv4 address with nobody else on <c>127.0.0.1</c>, and never when
/// another process holds the same address. A listener on IPv6 alone cannot be reached at
/// <c>127.0.0.1</c> at all; one on both families is in the IPv4 table too.
/// </para>
/// </summary>
internal static class ListeningPortTable
{
    private const int AddressFamilyInterNetwork = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ErrorSuccess = 0;
    private const uint ErrorInsufficientBuffer = 122;

    /// <summary>A table larger than this is treated as hostile rather than allocated.</summary>
    private const int MaxTableBytes = 8 * 1024 * 1024;

    /// <summary>Retries for the size-then-read race when the table grows between the two calls.</summary>
    private const int MaxSizeAttempts = 4;

    private const int RowBytes = 24;
    private const int RowLocalAddressOffset = 4;
    private const int RowLocalPortOffset = 8;
    private const int RowOwningPidOffset = 20;

    /// <summary><c>127.0.0.1</c> as the table stores it: network byte order, read as one integer.</summary>
    internal const uint LoopbackAddress = 0x0100007F;

    /// <summary><c>0.0.0.0</c>: the socket listens on every IPv4 address.</summary>
    internal const uint AnyAddress = 0;

    /// <summary>One listening IPv4 socket: the address and port it is bound to, and its process.</summary>
    internal readonly record struct Listener(uint Address, ushort Port, uint Pid);

    /// <summary>
    /// The ports on which a connection to <c>127.0.0.1</c> reaches <paramref name="pid"/> and no
    /// other process.
    /// </summary>
    public static IReadOnlyList<ushort> ForProcess(uint pid) => LoopbackPorts(ReadListeners(), pid);

    /// <summary>
    /// Picks <paramref name="pid"/>'s loopback ports out of the whole listener table. A connection
    /// to <c>127.0.0.1</c> goes to the socket bound to that address before one bound to every
    /// address, so another process on <c>127.0.0.1</c> always takes the port away, and another on
    /// every address does when this process is only there too.
    /// </summary>
    internal static IReadOnlyList<ushort> LoopbackPorts(IReadOnlyList<Listener> listeners, uint pid)
    {
        var ports = new List<ushort>();
        foreach (var owned in listeners)
        {
            if (owned.Pid != pid ||
                owned.Port == 0 ||
                owned.Address is not (LoopbackAddress or AnyAddress) ||
                ports.Contains(owned.Port))
            {
                continue;
            }

            var onLoopback = listeners.Any(other =>
                other.Pid == pid && other.Port == owned.Port && other.Address == LoopbackAddress);
            var contested = listeners.Any(other =>
                other.Pid != pid &&
                other.Port == owned.Port &&
                (other.Address == LoopbackAddress || (other.Address == AnyAddress && !onLoopback)));
            if (!contested)
            {
                ports.Add(owned.Port);
            }
        }

        return ports;
    }

    private static List<Listener> ReadListeners()
    {
        var listeners = new List<Listener>();
        var size = 0;
        var table = IntPtr.Zero;
        try
        {
            for (var attempt = 0; attempt < MaxSizeAttempts; attempt++)
            {
                var status = GetExtendedTcpTable(
                    table,
                    ref size,
                    false,
                    AddressFamilyInterNetwork,
                    TcpTableOwnerPidListener,
                    0);
                if (status == ErrorSuccess && table != IntPtr.Zero)
                {
                    ReadRows(table, size, listeners);
                    return listeners;
                }

                if (status != ErrorInsufficientBuffer || size is <= 0 or > MaxTableBytes)
                {
                    return listeners;
                }

                if (table != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(table);
                    table = IntPtr.Zero;
                }

                table = Marshal.AllocHGlobal(size);
            }
        }
        catch (OutOfMemoryException)
        {
            // A port list is never worth failing a refresh over; the caller falls back to discovery.
        }
        finally
        {
            if (table != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(table);
            }
        }

        return listeners;
    }

    private static void ReadRows(IntPtr table, int size, List<Listener> listeners)
    {
        var entries = Marshal.ReadInt32(table);
        if (entries <= 0)
        {
            return;
        }

        // The buffer the API filled is authoritative over its own entry count.
        var capacity = (size - sizeof(int)) / RowBytes;
        entries = Math.Min(entries, capacity);

        for (var index = 0; index < entries; index++)
        {
            var row = table + sizeof(int) + (index * RowBytes);
            listeners.Add(new Listener(
                (uint)Marshal.ReadInt32(row, RowLocalAddressOffset),
                ToHostPort(Marshal.ReadInt32(row, RowLocalPortOffset)),
                (uint)Marshal.ReadInt32(row, RowOwningPidOffset)));
        }
    }

    /// <summary>The table stores the port in network byte order inside the low word.</summary>
    internal static ushort ToHostPort(int networkOrderPort) =>
        (ushort)(((networkOrderPort & 0xFF) << 8) | ((networkOrderPort >> 8) & 0xFF));

    [DllImport("iphlpapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        int reserved);
}
