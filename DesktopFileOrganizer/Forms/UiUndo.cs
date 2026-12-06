using DesktopFileOrganizer.Models;
using DesktopFileOrganizer.Services;

namespace DesktopFileOrganizer.Forms;

static class UiUndo
{
    public static async Task<UndoResult> RunAsync(Form owner, CleanHistoryService history, string batchFile, Func<CleanBatchItemRecord, bool> confirmOnUi, CancellationTokenSource cancel)
    {
        using var cancelForm = new Form
        {
            Text = L.Get("History.UndoRunning"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(360, 120),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ControlBox = false
        };
        var label = new Label { Text = L.Get("History.UndoRunning"), AutoSize = false, Bounds = new Rectangle(16, 16, 328, 40) };
        var cancelButton = new Button { Name = "cancelUndo", Text = L.Get("Common.Cancel"), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        cancelButton.SetBounds(240, 72, 96, 32);
        cancelButton.Click += (_, _) => cancel.Cancel();
        cancelForm.Controls.Add(label);
        cancelForm.Controls.Add(cancelButton);
        cancelForm.CancelButton = cancelButton;
        cancelForm.Show(owner);
        try
        {
            return await Task.Run(() => history.Undo(batchFile, item =>
            {
                if (owner.IsDisposed)
                    return false;
                var accepted = false;
                owner.Invoke(() =>
                {
                    if (!owner.IsDisposed)
                        accepted = confirmOnUi(item);
                });
                return accepted;
            }, cancel.Token)).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return new UndoResult { Started = false, Message = L.Get("History.UndoCancelled") };
        }
        finally
        {
            if (!cancelForm.IsDisposed)
                cancelForm.Close();
        }
    }
}
