// The mice, as Windows devices: which there are, and turning them off and on (Device
// Manager's Disable / Enable, without the "across restarts" flag, so a restart always brings
// them back). Turning off and on needs admin rights: only the helper (src/Helper.cs) does it.
// Listing them needs none.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace NobsCursorCloak
{
    internal static class MouseDevices
    {
        /// <summary>The Mouse device class (GUID_DEVCLASS_MOUSE).</summary>
        private const string MouseClass = "{4d36e96f-e325-11ce-bfc1-08002be10318}";

        private const int CR_SUCCESS = 0;
        private const int CM_GETIDLIST_FILTER_PRESENT = 0x100;
        private const int CM_GETIDLIST_FILTER_CLASS = 0x200;
        private const int CM_LOCATE_DEVNODE_NORMAL = 0;
        /// <summary>Never ask for a restart; refuse instead.</summary>
        private const int CM_DISABLE_UI_NOT_OK = 0x4;
        private const int CM_PROB_DISABLED = 0x16;
        private const int DN_HAS_PROBLEM = 0x400;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_Size(out int length, string filter, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List(string filter, char[] buffer, int length, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNode(out int devInst, string deviceId, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out int status, out int problem, int devInst, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Disable_DevNode(int devInst, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Enable_DevNode(int devInst, int flags);

        /// <summary>
        /// The instance ids of the physical mice (HID mice: USB and Bluetooth mice and
        /// trackballs). Not touchpads on other buses, nor the remote desktop's mouse.
        /// </summary>
        public static List<string> HidMice()
        {
            var ids = new List<string>();
            int flags = CM_GETIDLIST_FILTER_CLASS | CM_GETIDLIST_FILTER_PRESENT;
            int length;
            if (CM_Get_Device_ID_List_Size(out length, MouseClass, flags) != CR_SUCCESS || length <= 1) return ids;
            var buffer = new char[length];
            if (CM_Get_Device_ID_List(MouseClass, buffer, length, flags) != CR_SUCCESS) return ids;
            int start = 0;
            for (int i = 0; i < length; i++)
            {
                if (buffer[i] != '\0') continue;
                if (i > start)
                {
                    string id = new string(buffer, start, i - start);
                    if (id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)) ids.Add(id);
                }
                start = i + 1;
            }
            return ids;
        }

        /// <summary>The device is turned off (Device Manager: disabled).</summary>
        public static bool IsDisabled(string id)
        {
            int devInst, status, problem;
            if (CM_Locate_DevNode(out devInst, id, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS) return false;
            if (CM_Get_DevNode_Status(out status, out problem, devInst, 0) != CR_SUCCESS) return false;
            return (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED;
        }

        /// <summary>Turns a device off (admin). Returns null, or why it failed.</summary>
        public static string Disable(string id)
        {
            int devInst;
            int result = CM_Locate_DevNode(out devInst, id, CM_LOCATE_DEVNODE_NORMAL);
            if (result == CR_SUCCESS) result = CM_Disable_DevNode(devInst, CM_DISABLE_UI_NOT_OK);
            return result == CR_SUCCESS ? null : "CONFIGRET 0x" + result.ToString("X");
        }

        /// <summary>Turns a device back on (admin). Returns null, or why it failed.</summary>
        public static string Enable(string id)
        {
            int devInst;
            int result = CM_Locate_DevNode(out devInst, id, CM_LOCATE_DEVNODE_NORMAL);
            if (result == CR_SUCCESS) result = CM_Enable_DevNode(devInst, 0);
            return result == CR_SUCCESS ? null : "CONFIGRET 0x" + result.ToString("X");
        }
    }
}
