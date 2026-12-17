namespace EasyDesk;

// A standard per-user Startup shortcut. Only the explicit dashboard action writes it.
internal sealed class StartPreference(string folder, string executable)
{
    private const string Label = "EasyDesk Community · Windows 登录时启动";
    private const string Argument = "--windows-logon";
    private string Shortcut => Path.Combine(folder,"EasyDesk Community.lnk");

    private bool Inspect(string file,bool write,bool requireCurrent)
    {
        Type kind=Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows 快捷方式组件不可用。");
        dynamic shell=Activator.CreateInstance(kind)!;
        try
        {
            dynamic entry=shell.CreateShortcut(file);
            try
            {
                if(write)
                {
                    entry.TargetPath=executable;
                    entry.Arguments=Argument;
                    entry.WorkingDirectory=Path.GetDirectoryName(executable);
                    entry.Description=Label;
                    entry.Save();
                }
                return (string)entry.Description==Label && (string)entry.Arguments==Argument &&
                    (!requireCurrent || string.Equals((string)entry.TargetPath,executable,StringComparison.OrdinalIgnoreCase));
            }
            finally { Marshal.FinalReleaseComObject(entry); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
    public bool Enabled
    {
        get
        {
            try { return File.Exists(Shortcut) && Inspect(Shortcut,false,true); }
            catch {return false;}
        }
    }

    public void Set(bool enabled)
    {
        if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder)||!Path.IsPathFullyQualified(executable))
            throw new InvalidOperationException("无法定位当前用户的启动文件夹。");
        bool exists=File.Exists(Shortcut);
        if(exists && !Inspect(Shortcut,false,false))
            throw new InvalidOperationException("启动文件夹已有同名快捷方式，未修改它。");
        if(enabled)
        {
            if(!File.Exists(executable))throw new FileNotFoundException("程序位置已更改。");
            Directory.CreateDirectory(folder);
            if (!Enabled)Inspect(Shortcut,true,true);
            if(!Enabled)throw new InvalidOperationException("未能保存开机启动设置。");
        }
        else if(exists) File.Delete(Shortcut);
    }
}
