using System;
using System.Linq;
using System.Globalization;

namespace HPEngine.Input;

internal enum TouchPart { Move, Jump, Cast, Pause }

// Positions use screen fractions. Untouched controls keep their original edge
// anchors in units of screen height, even on a different aspect ratio.
internal sealed class TouchLayout
{
    readonly (float X, float Y, float Scale)[] parts = new (float, float, float)[4];
    readonly Action<string> persist;
    float opacity, sensitivity;
    public float Opacity { get => opacity; set => opacity = Math.Clamp(value, .15f, 1); }
    public float Sensitivity { get => sensitivity; set => sensitivity = Math.Clamp(value, .25f, 3); }
    public bool Floating { get; set; }
    public bool LeftHanded { get; private set; }

    public TouchLayout(string saved = null, Action<string> persist = null)
    {
        this.persist = persist;
        Reset(false);
        if (saved == null) return;
        var fields = saved.Split(',');
        if (fields.Length != 16) return;
        var v = new float[fields.Length];
        for (int i = 0; i < fields.Length; ++i)
            if (!float.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return;
        Opacity = v[0];
        Sensitivity = v[1];
        Floating = v[2] != 0;
        LeftHanded = v[3] != 0;
        for (int i = 0; i < parts.Length; i++)
        {
            int j = 4 + i * 3;
            parts[i] = (v[j], v[j + 1], Math.Clamp(v[j + 2], .65f, 1.6f));
        }
    }

    public void Save()
    {
        if (persist == null) return;
        float[] values = [Opacity, Sensitivity, Floating ? 1 : 0, LeftHanded ? 1 : 0,
            .. parts.SelectMany(p => new[] { p.X, p.Y, p.Scale })];
        persist(string.Join(",", Array.ConvertAll(values, x => x.ToString("R", CultureInfo.InvariantCulture))));
    }

    public void Reset(bool leftHanded)
    {
        LeftHanded = leftHanded;
        Floating = true;
        Opacity = .7f;
        Sensitivity = 1;
        Array.Fill(parts, (-1f, -1f, 1f));
    }

    public void Mirror()
    {
        LeftHanded = !LeftHanded;
        for (int i = 0; i < parts.Length; ++i)
            if (parts[i].X >= 0) parts[i].X = 1 - parts[i].X;
    }

    public bool Crowded(TouchPart part, float width, float height)
    {
        var a = Circle(part, width, height);
        for (int i = 0; i < parts.Length; ++i)
        {
            if (i == (int)part) continue;
            var b = Circle((TouchPart)i, width, height);
            float dx = a.X - b.X, dy = a.Y - b.Y;
            float minimum = Math.Max(a.R + b.R, 1.25f * Math.Max(a.R, b.R));
            if (dx * dx + dy * dy < minimum * minimum) return true;
        }
        return false;
    }

    public float Scale(TouchPart part) => parts[(int)part].Scale;
    public void SetScale(TouchPart part, float value) => parts[(int)part].Scale = Math.Clamp(value, .65f, 1.6f);

    public void Move(TouchPart part, float x, float y, float width, float height)
    {
        if (width <= 0 || height <= 0) return;
        parts[(int)part] = (Math.Clamp(x / width, 0, 1), Math.Clamp(y / height, 0, 1), Scale(part));
    }

    public (float X, float Y, float R) Circle(TouchPart part, float width, float height)
    {
        var (x, y, r) = part switch
        {
            TouchPart.Move => (.22f * height, .76f * height, .12f),
            TouchPart.Jump => (width - .14f * height, .85f * height, .085f),
            TouchPart.Cast => (width - .34f * height, .87f * height, .075f),
            _ => (.07f * height, .07f * height, .045f)
        };
        var saved = parts[(int)part];
        if (LeftHanded) x = width - x;
        if (saved.X >= 0) (x, y) = (saved.X * width, saved.Y * height);
        float radius = r * height * saved.Scale;
        float margin = radius + .015f * height;
        return (Math.Clamp(x, margin, Math.Max(margin, width - margin)),
                Math.Clamp(y, margin, height - margin), radius);
    }

    public bool IsMovement(float x, float y, float width, float height)
    {
        var stick = Circle(TouchPart.Move, width, height);
        float dx = x - stick.X, dy = y - stick.Y;
        if (dx * dx + dy * dy <= 1.5625f * stick.R * stick.R) return true;
        if (!Floating) return false;
        return stick.X > width / 2 ? x > width * .6f : x < width * .4f;
    }
}
