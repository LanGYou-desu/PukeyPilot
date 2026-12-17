namespace PukeyPilot;

sealed partial class Dashboard
{
    // Run with a hidden test dashboard and a loopback-only endpoint.
    internal async Task CheckModelControls(Endpoint local,CancellationToken ct)
    {
        if(!local.Url.IsLoopback || local.Key!="")throw new InvalidOperationException();
        StartPosition=FormStartPosition.Manual;
        Location=new Point(-10000,-10000);
        Show();
        mode.SelectedIndex=1;
        url.Text=local.Url.AbsoluteUri;
        model.Text=local.Model;
        model.DroppedDown=true;
        while(model.Items.Count==0 || busy)await Task.Delay(20,ct);
        model.DroppedDown=false;
        if(model.Items.Count!=2 || model.Text!=local.Model || live.Checked)
            throw new InvalidOperationException("Model discovery failed");
        var probe=Controls.OfType<Button>().Single(b=>b.Text=="测试连接");
        foreach(var index in new[]{1,2})
        {
            mode.SelectedIndex=index;
            output.Clear();
            probe.PerformClick();
            while(busy)await Task.Delay(20,ct);
            if(!output.Text.Contains("决策格式检查通过") || live.Checked)
                throw new InvalidOperationException("Probe failed: "+output.Text);
        }
        url.Clear();
        if(model.Items.Count!=0) throw new InvalidOperationException("Stale model list");
        Close();
    }
}
