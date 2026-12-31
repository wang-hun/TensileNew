using System.Windows;
using System.Windows.Input;
using Point = System.Windows.Point;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;

namespace DICE.DisplacementMeasurement;

internal sealed class EditableImageRectangle
{
    internal enum Handle { Create, Move, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    private readonly Rect original;
    private readonly Point origin;
    private readonly double imageWidth;
    private readonly double imageHeight;
    private readonly Handle handle;

    public Rect Preview { get; private set; }

    public EditableImageRectangle(Rect original, Point origin, Handle handle, double imageWidth, double imageHeight)
    {
        this.original = original;
        this.origin = origin;
        this.handle = handle;
        this.imageWidth = imageWidth;
        this.imageHeight = imageHeight;
        Preview = handle == Handle.Create ? new Rect(origin, origin) : original;
    }

    public static Handle? HitTest(Rect rectangle, Point point, double tolerance)
    {
        if (rectangle.IsEmpty || point.X < rectangle.Left - tolerance || point.X > rectangle.Right + tolerance ||
            point.Y < rectangle.Top - tolerance || point.Y > rectangle.Bottom + tolerance) return null;
        bool left = Math.Abs(point.X - rectangle.Left) <= tolerance;
        bool right = Math.Abs(point.X - rectangle.Right) <= tolerance;
        bool top = Math.Abs(point.Y - rectangle.Top) <= tolerance;
        bool bottom = Math.Abs(point.Y - rectangle.Bottom) <= tolerance;
        if (left && top) return Handle.TopLeft;
        if (right && top) return Handle.TopRight;
        if (left && bottom) return Handle.BottomLeft;
        if (right && bottom) return Handle.BottomRight;
        if (left) return Handle.Left;
        if (right) return Handle.Right;
        if (top) return Handle.Top;
        if (bottom) return Handle.Bottom;
        return rectangle.Contains(point) ? Handle.Move : null;
    }

    public static Cursor CursorFor(Handle handle) => handle switch
    {
        Handle.Move => Cursors.SizeAll,
        Handle.Left or Handle.Right => Cursors.SizeWE,
        Handle.Top or Handle.Bottom => Cursors.SizeNS,
        Handle.TopLeft or Handle.BottomRight => Cursors.SizeNWSE,
        Handle.TopRight or Handle.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Cross
    };

    public void Update(Point point)
    {
        point = new Point(Math.Clamp(point.X, 0, imageWidth), Math.Clamp(point.Y, 0, imageHeight));
        if (handle == Handle.Create)
        {
            Preview = new Rect(origin, point);
            return;
        }
        double offsetX = point.X - origin.X;
        double offsetY = point.Y - origin.Y;
        if (handle == Handle.Move)
        {
            Preview = new Rect(Math.Clamp(original.X + offsetX, 0, imageWidth - original.Width),
                Math.Clamp(original.Y + offsetY, 0, imageHeight - original.Height), original.Width, original.Height);
            return;
        }
        double left = original.Left, right = original.Right, top = original.Top, bottom = original.Bottom;
        if (handle is Handle.Left or Handle.TopLeft or Handle.BottomLeft) left = Math.Clamp(left + offsetX, 0, right - 3);
        if (handle is Handle.Right or Handle.TopRight or Handle.BottomRight) right = Math.Clamp(right + offsetX, left + 3, imageWidth);
        if (handle is Handle.Top or Handle.TopLeft or Handle.TopRight) top = Math.Clamp(top + offsetY, 0, bottom - 3);
        if (handle is Handle.Bottom or Handle.BottomLeft or Handle.BottomRight) bottom = Math.Clamp(bottom + offsetY, top + 3, imageHeight);
        Preview = new Rect(new Point(left, top), new Point(right, bottom));
    }

    public Int32Rect ToPixelRectangle()
    {
        int left = Math.Max(0, (int)Math.Floor(Preview.Left));
        int top = Math.Max(0, (int)Math.Floor(Preview.Top));
        int right = Math.Min((int)imageWidth, (int)Math.Ceiling(Preview.Right));
        int bottom = Math.Min((int)imageHeight, (int)Math.Ceiling(Preview.Bottom));
        return new Int32Rect(left, top, right - left, bottom - top);
    }
}
