using System.Buffers.Binary;
using System.Text;

namespace Simplz.Upscale.Web.Cars;

/// <summary>Marks an MP4 or MOV file as 360 video, so that players let you look around (Google Spherical Video V1).</summary>
public static class Spherical
{
    private static readonly byte[] Id = Convert.FromHexString("ffcc8263f8554a938814587a02521fdd");
    private static readonly byte[] Text = Encoding.UTF8.GetBytes(
        """<?xml version="1.0"?><rdf:SphericalVideo xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:GSpherical="http://ns.google.com/videos/1.0/spherical/">""" +
        "<GSpherical:Spherical>true</GSpherical:Spherical><GSpherical:Stitched>true</GSpherical:Stitched><GSpherical:StitchingSoftware>Simplz.Upscale</GSpherical:StitchingSoftware>" +
        "<GSpherical:ProjectionType>equirectangular</GSpherical:ProjectionType></rdf:SphericalVideo>");

    private readonly record struct Atom(string Type, long Start, int Header, long End);

    /// <summary>Writes a tagged copy. The picture and sound are copied as they are.</summary>
    public static async Task TagAsync(string source, string target, CancellationToken ct = default)
    {
        await using var input = File.OpenRead(source);
        var index = Top(input).FirstOrDefault(a => a.Type == "moov");
        if (index is not { Type: "moov", Header: 8, End: var end } || end - index.Start > 1 << 30) throw new NotSupportedException("Only MP4 and MOV files can be marked as 360 video.");
        var moov = new byte[index.End - index.Start];
        input.Position = index.Start;
        await input.ReadExactlyAsync(moov, ct);
        if (moov.AsSpan().IndexOf(Id) >= 0) throw new NotSupportedException("This video is already marked as 360 video.");

        var box = new byte[8 + Id.Length + Text.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.ASCII.GetBytes("uuid", box.AsSpan(4));
        Id.CopyTo(box, 8);
        Text.CopyTo(box, 8 + Id.Length);

        var track = Inside(moov, 8, moov.Length).FirstOrDefault(a => a.Type == "trak" && IsVideo(moov, a));
        if (track.Type is null) throw new NotSupportedException("This file has no picture in it.");
        byte[] grown = [.. moov.AsSpan(0, (int)track.End), .. box, .. moov.AsSpan((int)track.End)];
        BinaryPrimitives.WriteInt32BigEndian(grown.AsSpan((int)track.Start), (int)(track.End - track.Start) + box.Length);
        BinaryPrimitives.WriteInt32BigEndian(grown, grown.Length);
        MoveOffsets(grown, 8, grown.Length, index.Start, box.Length);

        await using var output = File.Create(target);
        input.Position = 0;
        await CopyAsync(input, output, index.Start, ct);
        await output.WriteAsync(grown, ct);
        input.Position = index.End;
        await input.CopyToAsync(output, 1 << 20, ct);
    }

    private static async Task CopyAsync(Stream from, Stream to, long count, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        while (count > 0)
        {
            var read = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct);
            if (read == 0) throw new EndOfStreamException();
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
            count -= read;
        }
    }

    private static List<Atom> Top(Stream file)
    {
        var atoms = new List<Atom>();
        var head = new byte[16];
        for (long at = 0; at + 8 <= file.Length;)
        {
            file.Position = at;
            var read = file.ReadAtLeast(head, 16, throwOnEndOfStream: false);
            var atom = Read(head.AsSpan(0, read), at, file.Length);
            atoms.Add(atom);
            at = atom.End;
        }
        return atoms;
    }

    private static Atom Read(ReadOnlySpan<byte> head, long at, long end)
    {
        long size = BinaryPrimitives.ReadUInt32BigEndian(head);
        var header = 8;
        if (size == 1 && head.Length >= 16) (size, header) = (BinaryPrimitives.ReadInt64BigEndian(head[8..]), 16);
        else if (size == 0) size = end - at;
        if (size < header || size > end - at) throw new NotSupportedException("Only complete MP4 and MOV files can be marked as 360 video.");
        return new Atom(Encoding.Latin1.GetString(head.Slice(4, 4)), at, header, at + size);
    }

    private static IEnumerable<Atom> Inside(byte[] data, long start, long end)
    {
        for (var at = start; at + 8 <= end;)
        {
            var atom = Read(data.AsSpan((int)at, (int)Math.Min(16, end - at)), at, end);
            yield return atom;
            at = atom.End;
        }
    }

    private static bool IsVideo(byte[] moov, Atom track) =>
        Inside(moov, track.Start + track.Header, track.End).Where(a => a.Type == "mdia").SelectMany(a => Inside(moov, a.Start + a.Header, a.End))
            .Any(a => a.Type == "hdlr" && a.End - a.Start >= a.Header + 12 && Encoding.Latin1.GetString(moov, (int)a.Start + a.Header + 8, 4) == "vide");

    /// <summary>The index says where each piece of picture and sound is; pieces after the index moved.</summary>
    private static void MoveOffsets(byte[] moov, long start, long end, long after, int by)
    {
        foreach (var atom in Inside(moov, start, end))
        {
            if (atom.Type is "trak" or "mdia" or "minf" or "stbl") { MoveOffsets(moov, atom.Start + atom.Header, atom.End, after, by); continue; }
            if (atom.Type is not ("stco" or "co64")) continue;
            int at = (int)atom.Start + atom.Header + 4, width = atom.Type == "stco" ? 4 : 8;
            var count = BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(at));
            if (count > (atom.End - at - 4) / width) throw new NotSupportedException("The index of this file is damaged.");
            for (var i = 0; i < count; i++)
            {
                var entry = moov.AsSpan(at + 4 + i * width);
                if (width == 8)
                {
                    if (BinaryPrimitives.ReadInt64BigEndian(entry) is var far && far >= after) BinaryPrimitives.WriteInt64BigEndian(entry, far + by);
                }
                else if (BinaryPrimitives.ReadUInt32BigEndian(entry) is var near && near >= after) BinaryPrimitives.WriteUInt32BigEndian(entry, checked(near + (uint)by));
            }
        }
    }
}
