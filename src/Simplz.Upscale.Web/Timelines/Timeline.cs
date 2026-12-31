using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Simplz.Upscale.Web.Timelines;

[JsonConverter(typeof(JsonStringEnumConverter<Shape>))]
public enum Shape { Wide, Classic, Square, Tall, Around }

[JsonConverter(typeof(JsonStringEnumConverter<Quality>))]
public enum Quality { Draft, Standard, High }

[JsonConverter(typeof(JsonStringEnumConverter<LayerKind>))]
public enum LayerKind { Video, Picture, Text, Sound }

/// <summary>One piece of the main row. Pieces follow each other without gaps.</summary>
public sealed class Part
{
    public int Id { get; set; }

    /// <summary>A video or picture of the library. Empty for a black background.</summary>
    public Guid? VideoId { get; set; }
    public double From { get; set; }
    public double To { get; set; }
    public double Speed { get; set; } = 1;
    public int Volume { get; set; } = 100;

    /// <summary>Seconds in which the piece before it dissolves into this one.</summary>
    public double Fade { get; set; }

    /// <summary>Fill the picture and cut off what sticks out, instead of black bars.</summary>
    public bool Fill { get; set; }

    /// <summary>For 360 video: where to look, and how many degrees fit in the longest side.</summary>
    public int Yaw { get; set; }
    public int Pitch { get; set; }
    public int Field { get; set; } = 90;

    [JsonIgnore] public double Length => (To - From) / Speed;
    public Part Copy() => (Part)MemberwiseClone();
}

/// <summary>Something over the main row, or a sound next to it. Places and sizes are in percent of the picture.</summary>
public sealed class Layer
{
    public int Id { get; set; }
    public LayerKind Kind { get; set; }
    public Guid? VideoId { get; set; }

    /// <summary>When it starts in the project, and how long it lasts.</summary>
    public double At { get; set; }
    public double Length { get; set; } = 5;

    /// <summary>Where it starts in its own file.</summary>
    public double From { get; set; }
    public string Text { get; set; } = "";
    public string Colour { get; set; } = "#ffffff";

    /// <summary>The middle of it.</summary>
    public int X { get; set; } = 50;
    public int Y { get; set; } = 50;

    /// <summary>Width of a video or picture; height of one line of text.</summary>
    public int Size { get; set; } = 30;
    public int Opacity { get; set; } = 100;
    public int Volume { get; set; } = 100;
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }

    [JsonIgnore] public double End => At + Length;
    public Layer Copy() => (Layer)MemberwiseClone();
}

/// <summary>What a project says: the pieces of the main row, and the layers from the lowest to the highest.</summary>
public sealed class Timeline
{
    public Shape Shape { get; set; }

    /// <summary>For recordings of a 360 camera whose two lenses are not joined yet: how many degrees each sees.</summary>
    public int LensAngle { get; set; } = 187;
    public List<Part> Parts { get; set; } = [];
    public List<Layer> Layers { get; set; } = [];

    [JsonIgnore] public double Length => Parts.Sum(p => p.Length) - Parts.Skip(1).Sum(p => p.Fade);
    [JsonIgnore] public IEnumerable<Guid> Used => Parts.Select(p => p.VideoId).Concat(Layers.Select(l => l.VideoId)).OfType<Guid>().Distinct();

    public string Write() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
    public static Timeline Read(string text) => JsonSerializer.Deserialize<Timeline>(text, JsonSerializerOptions.Web)!;

    /// <summary>When each piece of the main row starts.</summary>
    public List<double> Starts()
    {
        var (starts, at) = (new List<double>(), 0.0);
        foreach (var part in Parts)
        {
            if (starts.Count > 0) at -= part.Fade;
            starts.Add(at);
            at += part.Length;
        }
        return starts;
    }

    public static (int Width, int Height) SizeOf(Shape shape, Quality quality) => (shape, quality) switch
    {
        (Shape.Wide, Quality.Draft) => (640, 360), (Shape.Wide, Quality.High) => (3840, 2160), (Shape.Wide, _) => (1920, 1080),
        (Shape.Classic, Quality.Draft) => (640, 480), (Shape.Classic, Quality.High) => (2880, 2160), (Shape.Classic, _) => (1440, 1080),
        (Shape.Square, Quality.Draft) => (480, 480), (Shape.Square, Quality.High) => (2160, 2160), (Shape.Square, _) => (1080, 1080),
        (Shape.Tall, Quality.Draft) => (360, 640), (Shape.Tall, Quality.High) => (2160, 3840), (Shape.Tall, _) => (1080, 1920),
        (_, Quality.Draft) => (1280, 640), (_, Quality.High) => (5760, 2880), _ => (3840, 1920)
    };
}

/// <summary>Times as people write them: 83.5, 1:23.5 or 1:02:03.</summary>
public static partial class Times
{
    [GeneratedRegex(@"^\s*(?:(?:(\d{1,2}):)?(\d{1,3}):)?(\d{1,6}(?:[.,]\d{1,3})?)\s*$")]
    private static partial Regex Pattern { get; }

    public static bool TryRead(string? text, out double seconds)
    {
        seconds = 0;
        if (Pattern.Match(text ?? "") is not { Success: true } m) return false;
        static double Number(Group g) => g.Success ? double.Parse(g.Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 0;
        seconds = Number(m.Groups[1]) * 3600 + Number(m.Groups[2]) * 60 + Number(m.Groups[3]);
        return true;
    }

    public static string Write(double seconds)
    {
        var tenths = Math.Round(Math.Max(0, seconds) * 100) / 100;
        var whole = (int)(tenths / 60);
        var rest = (tenths - whole * 60).ToString("00.##", CultureInfo.InvariantCulture);
        return whole >= 60 ? $"{whole / 60}:{whole % 60:00}:{rest}" : $"{whole}:{rest}";
    }
}
