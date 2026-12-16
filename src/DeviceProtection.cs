using System;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QingTing {
internal static class DeviceProtection {
    const uint IsVolumeDirtyControl=0x00090078;
    const uint StorageDeviceNumberControl=0x002D1080;
    const uint DeviceCapabilitiesProperty=0x10;
    const uint RemovableCapability=0x4;

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string name,uint access,FileShare share,IntPtr security,
        FileMode mode,uint flags,IntPtr template);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle volume,uint control,IntPtr input,uint inputLength,
        [Out] byte[] output,uint outputLength,out uint written,IntPtr overlapped);

    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern uint CM_Locate_DevNodeW(out uint node,string instanceId,uint flags);

    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);

    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern uint CM_Get_Device_IDW(uint node,StringBuilder instanceId,int length,uint flags);

    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern uint CM_Get_DevNode_Registry_PropertyW(uint node,uint property,IntPtr registryType,
        out uint value,ref uint length,uint flags);

    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern uint CM_Request_Device_EjectW(uint node,out uint vetoType,StringBuilder vetoName,int nameLength,uint flags);

    static byte[] QueryVolume(string root,uint control,int length) {
        string letter=root.TrimEnd('\\');
        if(letter.Length!=2 || !Char.IsLetter(letter[0]) || letter[1]!=':')return null;
        using(var handle=CreateFile(@"\\.\"+letter,0,FileShare.ReadWrite,IntPtr.Zero,FileMode.Open,0,IntPtr.Zero)){
            if(handle.IsInvalid)return null;
            byte[] output=new byte[length];
            uint written;
            return DeviceIoControl(handle,control,IntPtr.Zero,0,output,(uint)length,out written,IntPtr.Zero)
                && written>=length ? output : null;
        }
    }

    internal static bool? ReadDirtyFlag(string root) {
        if(!String.Equals(root,Path.GetPathRoot(root),StringComparison.OrdinalIgnoreCase))return false;
        var bytes=QueryVolume(root,IsVolumeDirtyControl,4);
        if(bytes!=null)return (BitConverter.ToUInt32(bytes,0)&1)!=0;
        try{
            using(var search=new ManagementObjectSearcher("SELECT VolumeDirty FROM Win32_LogicalDisk WHERE DeviceID='"+
                root.TrimEnd('\\')+"'"))
            using(var results=search.Get()){
                foreach(ManagementObject volume in results){
                    using(volume){return volume["VolumeDirty"] as bool?;}
                }
            }
        }catch(ManagementException){}catch(UnauthorizedAccessException){}catch(COMException){}
        return null;
    }

    internal static uint? FindEjectNode(string root) {
        var bytes=QueryVolume(root,StorageDeviceNumberControl,12);
        if(bytes==null || BitConverter.ToUInt32(bytes,0)!=7)return null;
        uint diskNumber=BitConverter.ToUInt32(bytes,4);
        using(var search=new ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index="+diskNumber))
        using(var results=search.Get()){
            foreach(ManagementObject disk in results){
                using(disk){
                    string deviceId=disk["PNPDeviceID"] as string;
                    uint node;
                    if(String.IsNullOrEmpty(deviceId) || CM_Locate_DevNodeW(out node,deviceId,0)!=0)return null;
                    bool removableMedia=new DriveInfo(root).DriveType==DriveType.Removable;
                    // Only allow the disk itself or the first physical USB device. Never climb to a hub.
                    for(int depth=0;depth<5;depth++){
                        var id=new StringBuilder(256);
                        if(CM_Get_Device_IDW(node,id,id.Capacity,0)!=0)return null;
                        string instanceId=id.ToString();
                        bool physicalUsb=instanceId.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase) &&
                            instanceId.Split('\\')[1].IndexOf("&MI_",StringComparison.OrdinalIgnoreCase)<0;
                        uint capabilities, length=4;
                        if((physicalUsb || (depth==0 && removableMedia)) &&
                            CM_Get_DevNode_Registry_PropertyW(node,DeviceCapabilitiesProperty,IntPtr.Zero,out capabilities,ref length,0)==0 &&
                            (capabilities&RemovableCapability)!=0)return node;
                        if(physicalUsb || CM_Get_Parent(out node,node,0)!=0)return null;
                    }
                }
            }
        }
        return null;
    }

    internal static void Eject(uint node) {
        var vetoName=new StringBuilder(260);
        uint vetoType;
        if(CM_Request_Device_EjectW(node,out vetoType,vetoName,vetoName.Capacity,0)!=0){
            if(vetoType==5 || vetoType==6)
                throw new IOException("设备仍有文件正在使用。请关闭正在访问设备的窗口或播放器，再试一次。");
            throw new IOException("Windows 无法安全弹出此设备。请在任务栏的「安全删除硬件」中查看。");
        }
    }
}
}
