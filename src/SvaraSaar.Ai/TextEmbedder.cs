using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace SvaraSaar.Ai;

/// <summary>Turns text into a unit-length vector; texts that mean the same thing get nearby vectors.</summary>
public interface ITextEmbedder
{
    /// <summary>Model id stored with every vector, so vectors from another model are never compared.</summary>
    string Model { get; }

    int Dimensions { get; }

    /// <summary>One vector per text. <paramref name="isQuery"/>: a question (true) or something said or written (false).</summary>
    IReadOnlyList<float[]> Embed(IReadOnlyList<string> texts, bool isQuery);
}

/// <summary>
/// A multilingual sentence model on this PC (ONNX Runtime, 8-bit): paraphrase-multilingual-MiniLM-L12-v2 by default
/// (50+ languages including Hindi; romanised Hinglish works too). XLM-R word pieces (SentencePiece), mean pooling over
/// the tokens, unit length. Optional prefixes for models trained with them (e5: "query: " / "passage: "). Nothing
/// leaves the PC.
/// </summary>
public sealed class SentenceEmbedder : ITextEmbedder, IDisposable
{
    private const int MaxTokens = 256;
    private readonly InferenceSession _session;
    private readonly SentencePieceTokenizer _tokenizer;
    private readonly bool _tokenTypes;

    private readonly string _queryPrefix;
    private readonly string _passagePrefix;

    public SentenceEmbedder(string modelPath, string sentencePiecePath, string model = "paraphrase-multilingual-minilm-l12-v2-int8", string queryPrefix = "", string passagePrefix = "")
    {
        Model = model;
        _queryPrefix = queryPrefix;
        _passagePrefix = passagePrefix;
        using (var sp = File.OpenRead(sentencePiecePath))
        {
            _tokenizer = SentencePieceTokenizer.Create(sp, false, false, null);
        }

        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
        _session = new InferenceSession(modelPath, options);
        _tokenTypes = _session.InputMetadata.ContainsKey("token_type_ids");
    }

    public string Model { get; }

    public int Dimensions => 384;

    /// <summary>XLM-R ids: &lt;s&gt;=0, &lt;/s&gt;=2, &lt;unk&gt;=3, every other piece = SentencePiece id + 1.</summary>
    public long[] Ids(string text)
    {
        var ids = new List<long>(64) { 0 };
        foreach (var t in _tokenizer.EncodeToTokens(text ?? "", out _).Take(MaxTokens - 2))
        {
            ids.Add(t.Id == 0 ? 3 : t.Id + 1);
        }

        ids.Add(2);
        return [.. ids];
    }

    public IReadOnlyList<float[]> Embed(IReadOnlyList<string> texts, bool isQuery)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var result = new float[texts.Count][];
        // Batches of similar length: less padding, less work. Results go back in the callers' order.
        foreach (var batch in texts.Select((t, i) => (Ids: Ids((isQuery ? _queryPrefix : _passagePrefix) + t), Index: i))
                                   .OrderBy(x => x.Ids.Length).Chunk(16))
        {
            var vectors = Run([.. batch.Select(b => b.Ids)]);
            for (var k = 0; k < batch.Length; k++)
            {
                result[batch[k].Index] = vectors[k];
            }
        }

        return result;
    }

    private List<float[]> Run(List<long[]> batch)
    {
        var width = batch.Max(b => b.Length);
        var ids = new long[batch.Count * width];
        var mask = new long[batch.Count * width];
        for (var b = 0; b < batch.Count; b++)
        {
            for (var t = 0; t < width; t++)
            {
                ids[(b * width) + t] = t < batch[b].Length ? batch[b][t] : 1;   // 1 = <pad>
                mask[(b * width) + t] = t < batch[b].Length ? 1 : 0;
            }
        }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, [batch.Count, width])),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, [batch.Count, width])),
        };
        if (_tokenTypes)
        {
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[ids.Length], [batch.Count, width])));
        }

        using var results = _session.Run(inputs);
        var hidden = results[0].AsTensor<float>();
        var dim = hidden.Dimensions[2];
        var vectors = new List<float[]>(batch.Count);
        for (var b = 0; b < batch.Count; b++)
        {
            var v = new float[dim];
            var n = batch[b].Length;
            for (var t = 0; t < n; t++)
            {
                for (var j = 0; j < dim; j++)
                {
                    v[j] += hidden[b, t, j];
                }
            }

            vectors.Add(Normalize(v));
        }

        return vectors;
    }

    public static float[] Normalize(float[] v)
    {
        ArgumentNullException.ThrowIfNull(v);
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        if (norm > 0)
        {
            for (var j = 0; j < v.Length; j++)
            {
                v[j] /= norm;
            }
        }

        return v;
    }

    public static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        float s = 0;
        for (var j = 0; j < a.Length && j < b.Length; j++)
        {
            s += a[j] * b[j];
        }

        return s;
    }

    public void Dispose() => _session.Dispose();
}
