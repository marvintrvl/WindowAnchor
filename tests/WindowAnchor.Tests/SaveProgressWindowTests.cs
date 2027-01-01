using WindowAnchor.UI;

namespace WindowAnchor.Tests;

public class SaveProgressWindowTests
{
    [Fact]
    public void SaveProgressWindow_closes_safely_before_first_render_on_sta_thread()
    {
        StaTestHost.Run(() =>
        {
            var window = new SaveProgressWindow("Fast Save Test");
            window.Show();
            window.CompleteAndClose();
            StaTestHost.PumpIdle();
        });
    }
}
