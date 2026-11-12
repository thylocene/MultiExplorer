using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Paints the unused portion of an owner-drawn Details header.</summary>
internal static class ListViewHeaderBackground
{
    internal static void ObserveNotification(ListView list, ref Message message)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (message.Msg != 0x004E /* WM_NOTIFY */ || message.LParam == IntPtr.Zero
            || !list.OwnerDraw || list.View != View.Details)
            return;

        var notification = Marshal.PtrToStructure<NotificationHeader>(message.LParam);
        if (notification.Code != -12 /* NM_CUSTOMDRAW */
            || notification.Window != NativeMethods.SendMessageI(list.Handle,
                NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero))
            return;

        var draw = Marshal.PtrToStructure<CustomDraw>(message.LParam);
        if (draw.Stage == 0x0001 /* CDDS_PREPAINT */)
        {
            // Preserve WinForms' request for per-column owner drawing. The empty
            // space has no column and therefore never gets DrawColumnHeader.
            message.Result = (IntPtr)(message.Result.ToInt64() | 0x0010 /* CDRF_NOTIFYPOSTPAINT */);
        }
        else if (draw.Stage == 0x0002 /* CDDS_POSTPAINT */ && draw.DeviceContext != IntPtr.Zero)
        {
            PaintTrailingArea(notification.Window, list.Columns.Count, draw.DeviceContext);
        }
    }

    private static unsafe void PaintTrailingArea(IntPtr header, int columnCount, IntPtr dc)
    {
        if (!NativeMethods.GetClientRect(header, out var client)) return;
        int left = client.Left;
        for (int index = 0; index < columnCount; index++)
        {
            NativeMethods.RECT column = default;
            if (NativeMethods.SendMessageI(header, 0x1207 /* HDM_GETITEMRECT */,
                    (IntPtr)index, (IntPtr)(&column)) == IntPtr.Zero)
                return;
            left = Math.Max(left, column.Right);
        }
        if (left >= client.Right || client.Bottom <= client.Top) return;

        // Use native header coordinates so reordering, scrolling and DPI scaling
        // all agree. Drawing into the supplied DC also covers WM_PRINTCLIENT and
        // keeps this inside the header's normal paint and clipping cycle.
        using Graphics graphics = Graphics.FromHdc(dc);
        using var background = new SolidBrush(ThemeManager.Surface);
        using var border = new Pen(ThemeManager.Border);
        graphics.FillRectangle(background,
            Rectangle.FromLTRB(left, client.Top, client.Right, client.Bottom));
        graphics.DrawLine(border, left, client.Bottom - 1, client.Right - 1, client.Bottom - 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        internal IntPtr Window;
        internal nuint Id;
        internal int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CustomDraw
    {
        internal NotificationHeader Header;
        internal uint Stage;
        internal IntPtr DeviceContext;
        internal NativeMethods.RECT Bounds;
        internal nuint Item;
        internal uint ItemState;
        internal IntPtr ItemParameter;
    }
}
