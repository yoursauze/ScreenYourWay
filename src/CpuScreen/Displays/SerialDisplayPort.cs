using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CpuScreen.Displays;

internal static class SerialDisplayPort
{
    internal static FileStream Open(string path, string name)
    {
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"COM-порт {name} занят или недоступен. Закройте другие программы управления экраном.", error);
        }

        try
        {
            var state = new CommState { Length = (uint)Marshal.SizeOf<CommState>() };
            if (!GetCommState(handle, ref state))
                throw PortError();
            state.BaudRate = 2_000_000;
            state.Flags = 0x1011; // Binary mode, DTR and RTS on, hardware/software flow control off.
            state.ByteSize = 8;
            state.Parity = 0;
            state.StopBits = 0;
            var timeouts = new CommTimeouts();
            if (!SetCommState(handle, ref state) || !SetCommTimeouts(handle, ref timeouts))
                throw PortError();

            return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 1, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static IOException PortError() =>
        new("Не удалось настроить последовательный USB-порт.", new Win32Exception(Marshal.GetLastWin32Error()));

    [StructLayout(LayoutKind.Sequential)]
    private struct CommState
    {
        internal uint Length;
        internal uint BaudRate;
        internal uint Flags;
        internal ushort Reserved;
        internal ushort XonLimit;
        internal ushort XoffLimit;
        internal byte ByteSize;
        internal byte Parity;
        internal byte StopBits;
        internal byte Xon;
        internal byte Xoff;
        internal byte Error;
        internal byte Eof;
        internal byte Event;
        internal ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        internal uint ReadInterval;
        internal uint ReadTotalMultiplier;
        internal uint ReadTotalConstant;
        internal uint WriteTotalMultiplier;
        internal uint WriteTotalConstant;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCommState(SafeFileHandle handle, ref CommState state);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCommState(SafeFileHandle handle, ref CommState state);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCommTimeouts(SafeFileHandle handle, ref CommTimeouts timeouts);
}
