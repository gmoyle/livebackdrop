using System.Text;
using LiveBackdrop.Core.Segmentation;
using Microsoft.ML.OnnxRuntime;

namespace LiveBackdrop.Core.Tests;

public class FixedSizeModelTests
{
    // Just enough of the ONNX file format to write a one-step model: y = x * k, for any size of x.
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    private static byte[] Num(int field, byte v) => new[] { (byte)(field << 3), v };
    private static byte[] Msg(int field, byte[] body) => Join(new[] { (byte)(field << 3 | 2), (byte)body.Length }, body);
    private static byte[] Text(int field, string s) => Msg(field, Encoding.UTF8.GetBytes(s));
    private static byte[] Value(int field, string name, byte[] dim) =>
        Msg(field, Join(Text(1, name), Msg(2, Msg(1, Join(Num(1, 1), Msg(2, Msg(1, dim)))))));

    private static byte[] TimesK() => Join(
        Num(1, 8), // IR version
        Msg(7, Join(
            Msg(1, Join(Text(1, "x"), Text(1, "k"), Text(2, "y"), Text(4, "Mul"))),
            Text(2, "g"),
            Value(11, "x", Text(2, "n")), Value(11, "k", Num(1, 1)),
            Value(12, "y", Text(2, "n")))),
        Msg(8, Num(2, 13))); // operator set

    private static OrtValue Floats(params float[] v) => OrtValue.CreateTensorValueFromMemory(v, new long[] { v.Length });

    [Fact]
    public void Sizes_and_the_known_value_are_built_in()
    {
        var shapes = new Dictionary<string, long[]> { ["x"] = new long[] { 3 }, ["y"] = new long[] { 3 } };
        using var before = new InferenceSession(TimesK());
        using var after = new InferenceSession(FixedSizeModel.Create(TimesK(), shapes, "k", 2.5f));
        Assert.Equal(new[] { "k", "x" }, before.InputMetadata.Keys.Order());
        Assert.Equal(new[] { "x" }, after.InputMetadata.Keys);
        Assert.Equal(new[] { 3 }, after.InputMetadata["x"].Dimensions);
        Assert.Equal(new[] { 3 }, after.OutputMetadata["y"].Dimensions);

        using var run = new RunOptions();
        using var x = Floats(1, 2, 3);
        using var y = after.Run(run, new[] { "x" }, new[] { x }, new[] { "y" });
        Assert.Equal(new[] { 2.5f, 5f, 7.5f }, y[0].GetTensorDataAsSpan<float>().ToArray());
    }

    [Fact]
    public void A_model_without_that_input_or_a_damaged_one_is_refused()
    {
        var none = new Dictionary<string, long[]>();
        Assert.Throws<InvalidDataException>(() => FixedSizeModel.Create(TimesK(), none, "other", 1));
        Assert.Throws<InvalidDataException>(() => FixedSizeModel.Create(TimesK()[..20], none, "k", 1));
        Assert.Throws<InvalidDataException>(() => FixedSizeModel.Create(Array.Empty<byte>(), none, "k", 1));
    }

    [Theory]
    [InlineData(512, 288, 256, 144, 32, 18)]
    [InlineData(768, 432, 256, 144, 32, 18)] // worked on at 512x288 inside
    [InlineData(576, 320, 256, 142, 32, 18)]
    [InlineData(192, 112, 96, 56, 12, 7)]
    public void Hidden_states_have_the_networks_own_sizes(int w, int h, int firstW, int firstH, int lastW, int lastH)
    {
        var shapes = RvmSegmenter.FixedShapes(w, h);
        Assert.Equal(new long[] { 1, 3, h, w }, shapes["src"]);
        Assert.Equal(new long[] { 1, 16, firstH, firstW }, shapes["r1i"]);
        Assert.Equal(new long[] { 1, 64, lastH, lastW }, shapes["r4o"]);
    }
}