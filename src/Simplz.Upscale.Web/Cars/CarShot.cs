namespace Simplz.Upscale.Web.Cars;

/// <summary>The part of the picture where the cars drive, in blocks. Bottom and Right are just outside it.</summary>
public sealed record Road(int Top, int Bottom, int Left, int Right);

/// <summary>Where the car was in one sample, in blocks.</summary>
public sealed record Place(int At, double X, int Left, int Right, int Top, int Bottom);

public sealed record Box(double X0, double Y0, double X1, double Y1, double Score = 1, bool Card = false)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
    public double X => (X0 + X1) / 2;
    public double Y => (Y0 + Y1) / 2;
    public Box Move(Box by, double times) => new(X0 + by.X0 * times, Y0 + by.Y0 * times, X1 + by.X1 * times, Y1 + by.Y1 * times);
    public Box Step(Box to, int frames) => new((to.X0 - X0) / frames, (to.Y0 - Y0) / frames, (to.X1 - X1) / frames, (to.Y1 - Y1) / frames);
}

/// <summary>Something that looks like a plate, followed through a shot. Late means that only the second look found it.</summary>
public sealed record PlateTrack(int Number, int First, int Last, int Middle, Box Box, bool Card, bool Late, bool Blur);

/// <summary>A person's choice, stored by place because track numbers change when a shot is made again.</summary>
public sealed record PlateFix(int Frame, double X, double Y, bool Blur)
{
    /// <summary>True when the choice was made for exactly this track, as the finished shot shows it.</summary>
    public bool IsFor(PlateTrack track) => Frame == track.Middle && X == track.Box.X && Y == track.Box.Y;
}

/// <summary>One passing car.</summary>
public sealed class CarShot
{
    public int Id { get; set; }

    /// <summary>The second at which it is largest.</summary>
    public double Peak { get; set; }
    public List<Place> Places { get; set; } = [];
    public string Car { get; set; } = "";
    public bool Out { get; set; }
    public bool Made { get; set; }
    public int Frames { get; set; }
    public List<PlateTrack> Tracks { get; set; } = [];
    public List<PlateFix> Fixes { get; set; } = [];

    /// <summary>Changes with every new version of its files, so that browsers do not show an old one.</summary>
    public long Version { get; set; }
}
