// Wav — leitura mínima de um WAV PCM 16 bits (o formato dos clipes de áudio do bridge).
//
// Percorre os chunks RIFF ("fmt " e "data"), lê taxa de amostragem, canais e bits, e calcula o nível RMS em dBFS a
// partir das amostras. Serve para mostrar que os bytes de clip.Data são o próprio arquivo; para algo sério
// (reconhecimento de fala, por exemplo), mande clip.Data direto à biblioteca/serviço.

public sealed record WavSummary(int SampleRate, int Channels, int BitsPerSample, long Frames, TimeSpan Duration, double RmsDb);

public static class Wav
{
    /// <summary>Resumo do WAV, ou nulo se não for RIFF/WAVE PCM 16 bits.</summary>
    public static WavSummary? Analyze(byte[] wav)
    {
        if (wav.Length < 12 || Tag(wav, 0) != "RIFF" || Tag(wav, 8) != "WAVE")
        {
            return null;
        }

        int sampleRate = 0, channels = 0, bits = 0;
        var pos = 12;
        while (pos + 8 <= wav.Length)
        {
            var id = Tag(wav, pos);
            var size = BitConverter.ToInt32(wav, pos + 4);
            var body = pos + 8;
            if (size < 0 || size > wav.Length - body)
            {
                size = wav.Length - body; // tamanho ausente ou truncado: usa o que houver
            }

            if (id == "fmt " && size >= 16)
            {
                channels = BitConverter.ToInt16(wav, body + 2);
                sampleRate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == "data")
            {
                if (bits != 16 || channels <= 0 || sampleRate <= 0)
                {
                    return null;
                }

                var samples = size / 2;
                double sum = 0;
                for (var i = 0; i < samples; i++)
                {
                    var s = BitConverter.ToInt16(wav, body + (i * 2)) / 32768.0;
                    sum += s * s;
                }

                var rms = samples > 0 ? Math.Sqrt(sum / samples) : 0;
                var db = rms > 0 ? 20 * Math.Log10(rms) : double.NegativeInfinity;
                long frames = samples / channels;
                return new WavSummary(sampleRate, channels, bits, frames, TimeSpan.FromSeconds((double)frames / sampleRate), db);
            }

            pos = body + size + (size & 1); // chunks ocupam um número par de bytes
        }

        return null;
    }

    private static string Tag(byte[] bytes, int offset) =>
        offset + 4 <= bytes.Length ? System.Text.Encoding.ASCII.GetString(bytes, offset, 4) : string.Empty;
}
