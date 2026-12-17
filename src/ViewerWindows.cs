using System.Windows;

namespace EasyDesk;

internal interface IRemoteViewer
{
    Computer Target { get; }
    Task<LinkReply> Request(string kind,string data,CancellationToken token);
}

internal static class WindowLayout
{
    public static void Arrange(IEnumerable<ControllerWindow> windows)
    {
        var items=windows.ToArray();
        if(items.Length<1)return;
        Rect r=SystemParameters.WorkArea;
        int columns=(int)Math.Ceiling(Math.Sqrt(items.Length));
        int rows=(items.Length+columns-1)/columns;
        double width=Math.Floor(r.Width/columns),height=Math.Floor(r.Height/rows);
        for(int i=0;i<items.Length;i++)
        {
            var window=items[i];
            window.WindowState=WindowState.Normal;
            window.Left=r.Left+(i%columns)*width;window.Top=r.Top+(i/columns)*height;
            window.Width=width;window.Height=height;
            window.Activate();
        }
    }
}

internal sealed class ViewerWindows(Action<object> post)
{
    private readonly Dictionary<string,ControllerWindow> windows=[];
    private readonly Dictionary<string,TaskCompletionSource<LinkReply>> waiting=[];
    private sealed record Child(Computer Target,ViewerWindows Parent) : IRemoteViewer
    {
        public Task<LinkReply> Request(string kind,string data,CancellationToken token)=>
            Parent.Request(Target.Id,kind,data,token);
    }

    internal IRemoteViewer ForTarget(Computer target)=>new Child(target,this);
    public void Restrict(ISet<string> ids)
    {
        foreach(var item in windows.ToArray())if(!ids.Contains(item.Key))item.Value.Close();
    }
    public bool Open(Computer target,bool control=true,bool temporary=false)
    {
        if(target.Self||target.Id==null||target.Name is not {Length:>0 and <=64}||target.Name.Any(char.IsControl)||
           (target.Id!="main" && (target.Id.Length!=32||!target.Id.All(char.IsAsciiHexDigit))))return false;
        if(windows.TryGetValue(target.Id,out var open))
        {
            if(!open.IsVisible)open.Show();
            if(open.WindowState==WindowState.Minimized)open.WindowState=WindowState.Normal;
            open.Activate();return true;
        }
        var window=new ControllerWindow(ForTarget(target),viewerControl:control,temporaryViewer:temporary);
        windows.Add(target.Id,window);
        window.Closed+=(_,_)=>{windows.Remove(target.Id);Notify();};
        window.Show();Notify();
        return true;
    }
    public void Arrange()=>WindowLayout.Arrange(windows.Values);
    private void Notify()=>post(new {type="windowState",ids=windows.Keys.ToArray()});
    public void Close()
    {
        foreach(var w in windows.Values.ToArray())w.Close();
        windows.Clear();
        foreach(var t in waiting.Values)t.TrySetResult(new LinkReply(410));
        waiting.Clear();
    }
    public void Deliver(string key,string body)
    {
        if(!waiting.TryGetValue(key,out var waiter))return;
        var result=JsonSerializer.Deserialize<LinkReply>(body,LinkCodec.Json);
        waiter.TrySetResult(result??new LinkReply(503));
    }
    private async Task<LinkReply> Request(string target,string kind,string data,CancellationToken token)
    {
        if (kind is not ("frame" or "displays" or "input" or "leave")||data.Length>32768)return new(400);
        var t=new TaskCompletionSource<LinkReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        string key=Guid.NewGuid().ToString("N");
        waiting.Add(key,t);
        try
        {
            post(new { type="windowRequest",key,target,kind,data });
            return await t.Task.WaitAsync(TimeSpan.FromSeconds(12),token);
        }
        catch(OperationCanceledException){return new(410);}
        catch(TimeoutException){return new(503);}
        finally{waiting.Remove(key);}
    }
}
