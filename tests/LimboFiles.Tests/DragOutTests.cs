using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using LimboFiles.App.Services;

namespace LimboFiles.Tests;

/// <summary>Drag-out must offer what File Explorer offers, so apps like Illustrator open the file instead of placing a picture.</summary>
public class DragOutTests
{
    [Fact]
    public void Drag_data_is_the_shell_object_with_explorer_formats()
    {
        var dir = Path.Combine(Path.GetTempPath(), "LimboFilesTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "Brush.11.03.eps");
        File.WriteAllText(file, "%!PS-Adobe-3.0 EPSF-3.0");
        try
        {
            RunSta(() =>
            {
                var pointer = ShellDragDrop.CreateDataObject(file);
                try
                {
                    var data = new DataObject(Marshal.GetObjectForIUnknown(pointer));
                    var formats = data.GetFormats(autoConvert: false);
                    Assert.Contains("Shell IDList Array", formats);          // what Explorer-aware apps look for
                    Assert.Contains(DataFormats.FileDrop, data.GetFormats());
                    var dropped = Assert.Single((string[])data.GetData(DataFormats.FileDrop)!);
                    Assert.Equal(file, dropped, ignoreCase: true);
                }
                finally
                {
                    Marshal.Release(pointer);
                }
            });
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}