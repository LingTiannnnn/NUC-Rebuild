using System.Runtime.InteropServices;

namespace NUCFix.Osd
{
    internal static class OsdKeyState
    {
        private const int VkCapital = 0x14;

        public static bool CapsOn()
        {
            return (GetKeyState(VkCapital) & 1) != 0;
        }

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);
    }
}