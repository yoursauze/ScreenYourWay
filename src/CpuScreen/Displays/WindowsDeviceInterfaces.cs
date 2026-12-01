using System.Runtime.InteropServices;

namespace CpuScreen.Displays;

internal static class WindowsDeviceInterfaces
{
    internal static readonly Guid Hid = new("4D1E55B2-F16F-11CF-88CB-001111000030");
    internal static readonly Guid ComPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");
    private const uint ConfigSuccess = 0;
    private const uint ConfigBufferSmall = 0x1A;
    private const uint PresentInterfaces = 0;

    internal static IEnumerable<string> GetPaths(Guid classGuid, string prefix)
    {
        // A device can arrive between the size query and the list query.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint result = CM_Get_Device_Interface_List_SizeW(out uint length, ref classGuid,
                nint.Zero, PresentInterfaces);
            if (result != ConfigSuccess)
                throw EnumerationError(result);

            var paths = new char[length];
            result = CM_Get_Device_Interface_ListW(ref classGuid, nint.Zero, paths, length, PresentInterfaces);
            if (result == ConfigBufferSmall)
                continue;
            if (result != ConfigSuccess)
                throw EnumerationError(result);

            for (int start = 0; start < paths.Length && paths[start] != '\0';)
            {
                int end = Array.IndexOf(paths, '\0', start);
                if (end < 0)
                    break;

                string path = new(paths, start, end - start);
                if (PathMatches(path, prefix))
                    yield return path;
                start = end + 1;
            }

            yield break;
        }

        throw EnumerationError(ConfigBufferSmall);
    }

    internal static bool PathMatches(string path, string prefix) => path.Length > prefix.Length &&
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && path[prefix.Length] is '#' or '&';

    private static IOException EnumerationError(uint result) =>
        new($"Не удалось перечислить USB-интерфейсы Windows (код 0x{result:X}).");

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid classGuid,
        nint instanceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid classGuid, nint instanceId,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2, SizeParamIndex = 3)] char[] buffer,
        uint length, uint flags);

}
