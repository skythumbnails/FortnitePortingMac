using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Clowd.Clipboard;

namespace FortnitePorting.Models.Clipboard;

public class AvaloniaClipboard : ClipboardStaticBase<AvaloniaClipboardHandle, Bitmap>
{
    // the base class talks to the Windows clipboard through Win32 and GDI+, neither of which exists on macOS;
    // there the image goes to the pasteboard as PNG through Avalonia
    public static async Task CopyImageAsync(Bitmap? image)
    {
        if (image is null) return;

        if (!OperatingSystem.IsMacOS())
        {
            await SetImageAsync(image);
            return;
        }

        using var stream = new MemoryStream();
        image.Save(stream);

        var data = new DataObject();
        data.Set("public.png", stream.ToArray());
        await App.Clipboard.SetDataObjectAsync(data);
    }
}