namespace DesktopFileOrganizer.Forms;

partial class FrmMain
{
    private void InitializeComponent()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _runCts?.Dispose();
            _scheduler.Dispose();
        }

        base.Dispose(disposing);
    }
}
