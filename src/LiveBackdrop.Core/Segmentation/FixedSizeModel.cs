using System.Buffers.Binary;
using System.Text;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>
/// Rewrites an ONNX model so its inputs and outputs have set sizes, and an input with one known
/// value is built in. Knowing every size beforehand lets DirectML prepare the whole network as one
/// piece of GPU work, instead of going back and forth with the processor on each frame.
/// Only the few fields involved are touched; the rest of the file is copied as it is.
/// </summary>
internal static class FixedSizeModel
{
    // Field numbers from onnx.proto.
    private const int ModelGraph = 7, GraphInitializer = 5, GraphInput = 11, GraphOutput = 12;
    private const int WireVarint = 0, WireFixed64 = 1, WireBytes = 2, WireFixed32 = 5;

    /// <param name="shapes">Sizes for each input and output. Ones the model has but this lacks are left alone.</param>
    /// <param name="constant">An input (float, one value) that stops being one.</param>
    public static byte[] Create(byte[] model, IReadOnlyDictionary<string, long[]> shapes, string constant, float value)
    {
        var all = model.AsMemory();
        var head = new List<ReadOnlyMemory<byte>>();
        var tail = new List<ReadOnlyMemory<byte>>();
        var graph = new List<ReadOnlyMemory<byte>>();
        bool haveGraph = false, haveConstant = false;
        foreach (var top in Fields(all))
        {
            if (top.Number != ModelGraph) { (haveGraph ? tail : head).Add(top.Raw); continue; }
            haveGraph = true;
            foreach (var g in Fields(top.Body))
            {
                if (g.Number is not (GraphInput or GraphOutput)) { graph.Add(g.Raw); continue; }
                string name = Name(g.Body);
                if (g.Number == GraphInput && name == constant) haveConstant = true;
                else graph.Add(shapes.TryGetValue(name, out var dims) ? Bytes(g.Number, FloatTensorInfo(name, dims)) : g.Raw);
            }
        }
        if (!haveGraph || !haveConstant) throw new InvalidDataException($"The model has no input called {constant}.");

        var raw = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(raw, value);
        // TensorProto: dims = 1, data_type = FLOAT, name, raw_data.
        graph.Add(Bytes(GraphInitializer, Join(Number(1, 1), Number(2, 1), Bytes(8, Encoding.UTF8.GetBytes(constant)), Bytes(9, raw))));

        head.Add(Join(Varint((ModelGraph << 3) | WireBytes), Varint((ulong)graph.Sum(p => (long)p.Length))));
        head.AddRange(graph);
        head.AddRange(tail);
        var result = new byte[head.Sum(p => (long)p.Length)];
        int at = 0;
        foreach (var part in head) { part.Span.CopyTo(result.AsSpan(at)); at += part.Length; }
        return result;
    }

    private readonly record struct Field(int Number, ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> Raw);

    private static IEnumerable<Field> Fields(ReadOnlyMemory<byte> data)
    {
        int at = 0;
        while (at < data.Length)
        {
            int start = at;
            ulong key = ReadVarint(data.Span, ref at);
            int body = at;
            long length = 0;
            switch ((int)(key & 7))
            {
                case WireVarint: ReadVarint(data.Span, ref at); break;
                case WireFixed64: length = 8; break;
                case WireFixed32: length = 4; break;
                case WireBytes:
                    ulong n = ReadVarint(data.Span, ref at);
                    if (n > int.MaxValue) throw new InvalidDataException("This isn't a readable ONNX model.");
                    length = (long)n;
                    body = at;
                    break;
                default: throw new InvalidDataException("This isn't a readable ONNX model.");
            }
            if (at + length > data.Length) throw new InvalidDataException("The ONNX model ends too early.");
            at += (int)length;
            yield return new Field((int)(key >> 3), data[body..at], data[start..at]);
        }
    }

    private static string Name(ReadOnlyMemory<byte> valueInfo)
    {
        foreach (var f in Fields(valueInfo)) if (f.Number == 1) return Encoding.UTF8.GetString(f.Body.Span);
        return "";
    }

    /// <summary>ValueInfoProto: name, and a float tensor type with these sizes.</summary>
    private static byte[] FloatTensorInfo(string name, long[] dims)
    {
        var shape = Join(dims.Select(d => Bytes(1, Number(1, (ulong)d))).ToArray());
        return Join(Bytes(1, Encoding.UTF8.GetBytes(name)), Bytes(2, Bytes(1, Join(Number(1, 1), Bytes(2, shape)))));
    }

    private static byte[] Number(int field, ulong value) => Join(Varint((ulong)field << 3 | WireVarint), Varint(value));
    private static byte[] Bytes(int field, byte[] body) => Join(Varint((ulong)field << 3 | WireBytes), Varint((ulong)body.Length), body);
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] Varint(ulong v)
    {
        var bytes = new List<byte>(10);
        for (; v > 127; v >>= 7) bytes.Add((byte)(v & 127 | 128));
        bytes.Add((byte)v);
        return bytes.ToArray();
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int at)
    {
        ulong v = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (at >= data.Length) throw new InvalidDataException("The ONNX model ends too early.");
            byte b = data[at++];
            v |= (ulong)(b & 127) << shift;
            if (b < 128) return v;
        }
        throw new InvalidDataException("This isn't a readable ONNX model.");
    }
}