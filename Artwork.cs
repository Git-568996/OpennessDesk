using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Developer-only generator for the multi-resolution Windows icon. Not included in the application.
internal static class Artwork
{
    private static byte[] Draw(int size)
    {
        const int side = 512;
        var sky = Color.FromArgb(59, 201, 255);
        var blue = Color.FromArgb(25, 65, 218);
        using (var art = new Bitmap(side, side, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(art))
        using (var tile = new GraphicsPath())
        using (var shade = new LinearGradientBrush(new Point(25, 0), new Point(39, 64), sky, blue))
        using (var rim = new LinearGradientBrush(new Point(0, 1), new Point(0, 63),
            Color.FromArgb(125, Color.White), Color.FromArgb(24, Color.White)))
        using (var edge = new Pen(rim, 0.8f))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(side / 64f, side / 64f);
            shade.InterpolationColors = new ColorBlend {
                Positions = new[] { 0f, 0.53f, 1f },
                Colors = new[] { sky, Color.FromArgb(12, 125, 253), blue }
            };
            tile.AddBezier(1.5f, 22, 1.5f, 6, 6, 1.5f, 22, 1.5f);
            tile.AddBezier(42, 1.5f, 58, 1.5f, 62.5f, 6, 62.5f, 22);
            tile.AddBezier(62.5f, 42, 62.5f, 58, 58, 62.5f, 42, 62.5f);
            tile.AddBezier(22, 62.5f, 6, 62.5f, 1.5f, 58, 1.5f, 42);
            tile.CloseFigure();
            g.FillPath(shade, tile);
            g.DrawPath(edge, tile);

            void Plug(float offset, Brush body, Brush pins)
            {
                var state = g.Save();
                g.TranslateTransform(33, 35 + offset);
                g.RotateTransform(38);
                using (var contact = new Pen(pins, 5.5f))
                using (var lead = new Pen(body, 6.4f))
                {
                    lead.StartCap = lead.EndCap = LineCap.Round;
                    contact.StartCap = contact.EndCap = LineCap.Round;
                    g.DrawLine(contact, -7, -21, -7, -11);
                    g.DrawLine(contact, 7, -21, 7, -11);
                    g.DrawBezier(lead, 0, 10, 0, 24, -17, 24, -17, 11);
                    g.FillEllipse(body, -13, -13, 26, 26);
                    g.FillRectangle(body, -13, -10, 26, 11);
                    g.DrawLine(lead, -13, -9, 13, -9);
                }
                g.Restore(state);
            }
            using (var shadow = new SolidBrush(Color.FromArgb(8, 0, 25, 109)))
            using (var enamel = new LinearGradientBrush(new Point(0, -15), new Point(0, 26),
                Color.White, Color.FromArgb(224, 238, 255)))
            using (var gold = new LinearGradientBrush(new Point(0, -25), new Point(0, -10),
                Color.FromArgb(255, 242, 169), Color.FromArgb(255, 183, 44)))
            {
                for (int i = 8; i > 0; --i) Plug(i * 0.25f, shadow, shadow);
                Plug(0, enamel, gold);
                g.FillEllipse(shade, 29, 31, 8, 8);
            }
            using (var frame = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var layer = Graphics.FromImage(frame))
            using (var encoded = new MemoryStream())
            {
                layer.InterpolationMode = InterpolationMode.HighQualityBicubic;
                layer.PixelOffsetMode = PixelOffsetMode.Half;
                layer.DrawImage(art, new Rectangle(0, 0, size, size));
                frame.Save(encoded, ImageFormat.Png);
                return encoded.ToArray();
            }
        }
    }

    public static void Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        var frames = Array.ConvertAll(sizes, Draw);
        using (var output = new BinaryWriter(File.Create(args[0])))
        {
            output.Write((short)0);
            output.Write((short)1);
            output.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; ++i)
            {
                output.Write((byte)sizes[i]);
                output.Write((byte)sizes[i]);
                output.Write((short)0);
                output.Write((short)1);
                output.Write((short)32);
                output.Write(frames[i].Length);
                output.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] png in frames) output.Write(png);
        }
    }
}
