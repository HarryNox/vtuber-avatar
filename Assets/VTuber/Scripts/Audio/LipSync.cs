using System;
using System.IO;
using UnityEngine;
using VTuber.App;

namespace VTuber.Audio
{
    public sealed class LipSync : MonoBehaviour
    {
        public VowelAnalyzer Analyzer { get; } = new VowelAnalyzer();
        public string MicDevice { get; private set; } = "";
        public string Status { get; private set; } = "";
        public bool UsingFile => _fileSamples != null;
        public bool FileFinished => _fileSamples != null && _filePosition >= _fileSamples.Length;

        public float Aa { get; private set; }
        public float Ih { get; private set; }
        public float Ou { get; private set; }
        public float Ee { get; private set; }
        public float Oh { get; private set; }

        AudioClip _mic;
        int _micPosition;
        const int Chunk = 256;
        float[] _chunk = new float[Chunk];

        float[] _fileSamples;
        int _fileRate;
        int _filePosition;
        double _fileClock;
        bool _fileLoop;

        readonly float[] _weights = new float[5];
        static readonly float[] Silence = new float[256];

        public static string[] Devices => Microphone.devices;

        public void StartMicrophone(string device)
        {
            StopInput();
            var devices = Microphone.devices;
            if (devices.Length == 0)
            {
                Status = "マイクが見つかりません";
                return;
            }
            string chosen = Array.IndexOf(devices, device) >= 0 ? device : devices[0];
            Microphone.GetDeviceCaps(chosen, out int minFreq, out int maxFreq);
            int rate = maxFreq == 0 ? 48000 : Mathf.Clamp(48000, Mathf.Max(minFreq, 8000), maxFreq);
            _mic = Microphone.Start(chosen, true, 1, rate);
            _micPosition = 0;
            MicDevice = chosen;
            Analyzer.Reset();
            Status = _mic == null ? "マイクを開始できません（マイクの許可を確認してください）" : "";
        }

        public void StartFile(string path, bool loop = false)
        {
            StopInput();
            try
            {
                (_fileSamples, _fileRate) = ReadWav(path);
                _filePosition = 0;
                _fileClock = 0;
                _fileLoop = loop;
                MicDevice = Path.GetFileName(path);
                Analyzer.Reset();
                Status = "";
            }
            catch (Exception e)
            {
                Status = "音声ファイルを読めません: " + e.Message;
            }
        }

        public void StopInput()
        {
            if (_mic != null)
            {
                Microphone.End(MicDevice);
                Destroy(_mic);
                _mic = null;
            }
            _fileSamples = null;
            MicDevice = "";
        }

        void OnDisable() => StopInput();

        void Update()
        {
            float dt = Time.deltaTime;
            if (_mic != null) ReadMicrophone();
            else if (_fileSamples != null) ReadFile(dt);
            Analyzer.Analyze(dt);
        }

        void ReadMicrophone()
        {
            int pos = Microphone.GetPosition(MicDevice);
            if (pos < 0) return;
            int length = _mic.samples;
            int available = (pos - _micPosition + length) % length;
            int channels = _mic.channels;
            if (_chunk.Length != Chunk * channels) _chunk = new float[Chunk * channels];
            while (available >= Chunk)
            {
                _mic.GetData(_chunk, _micPosition);
                if (channels > 1)
                {
                    for (int i = 0; i < Chunk; i++)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++) sum += _chunk[i * channels + c];
                        _chunk[i] = sum / channels;
                    }
                }
                Analyzer.Push(_chunk, 0, Chunk, _mic.frequency);
                _micPosition = (_micPosition + Chunk) % length;
                available -= Chunk;
            }
        }

        void ReadFile(float dt)
        {
            _fileClock += dt;
            if (_fileLoop && _filePosition >= _fileSamples.Length)
            {
                _filePosition = 0;
                _fileClock = dt;
            }
            int target = Math.Min(_fileSamples.Length, (int)(_fileClock * _fileRate));
            int count = target - _filePosition;
            if (count > 0)
            {
                Analyzer.Push(_fileSamples, _filePosition, count, _fileRate);
                _filePosition = target;
            }
            else if (_filePosition >= _fileSamples.Length)
            {
                Analyzer.Push(Silence, 0, Silence.Length, _fileRate);
            }
        }

        // Combines the vowel estimate from audio with the mouth shape seen by the camera.
        public void Mix(AppSettings s, float cameraOpen, float cameraWide, float dt)
        {
            Analyzer.FormantScale = s.formantScale;
            Analyzer.NoiseGate = s.noiseGate;
            Analyzer.Gain = s.micGain;

            Span<float> camera = stackalloc float[5];
            float wide = Mathf.Clamp01(cameraWide), narrow = Mathf.Clamp01(-cameraWide);
            float round = 1f - wide;
            camera[VowelAnalyzer.A] = cameraOpen * (1f - wide * 0.6f) * (1f - narrow * 0.7f);
            camera[VowelAnalyzer.I] = Mathf.Min(cameraOpen * 2f, 0.6f) * wide * (1f - cameraOpen);
            camera[VowelAnalyzer.U] = Mathf.Min(cameraOpen * 2.5f, 0.7f) * narrow * (1f - cameraOpen) * round;
            camera[VowelAnalyzer.E] = cameraOpen * wide * 0.8f;
            camera[VowelAnalyzer.O] = cameraOpen * narrow * 0.9f;

            Span<float> target = stackalloc float[5];
            float level = Analyzer.Level;
            bool voiced = level > 0.05f;
            switch (s.lipSyncMode)
            {
                case LipSyncMode.CameraOnly:
                    for (int i = 0; i < 5; i++) target[i] = camera[i];
                    break;
                case LipSyncMode.MicOnly:
                    for (int i = 0; i < 5; i++) target[i] = Analyzer.Probabilities[i] * level;
                    break;
                default:
                    if (voiced)
                    {
                        float amplitude = Mathf.Max(level, cameraOpen * 0.9f);
                        float camSum = 0f;
                        for (int i = 0; i < 5; i++) camSum += camera[i];
                        float camWeight = camSum > 0.05f ? 0.25f : 0f;
                        for (int i = 0; i < 5; i++)
                        {
                            float camShape = camSum > 0.05f ? camera[i] / camSum : 0f;
                            target[i] = Mathf.Lerp(Analyzer.Probabilities[i], camShape, camWeight) * amplitude;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < 5; i++) target[i] = camera[i] * 0.75f;
                    }
                    break;
            }

            float strength = s.vowelStrength;
            for (int i = 0; i < 5; i++)
            {
                float t = Mathf.Clamp01(target[i] * strength);
                float k = t > _weights[i] ? dt / 0.035f : dt / 0.09f;
                _weights[i] = Mathf.Lerp(_weights[i], t, Mathf.Clamp01(k));
            }
            Aa = _weights[0];
            Ih = _weights[1];
            Ou = _weights[2];
            Ee = _weights[3];
            Oh = _weights[4];
        }

        static (float[] samples, int rate) ReadWav(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 44 || bytes[0] != 'R' || bytes[8] != 'W') throw new InvalidDataException("WAVではありません");
            int pos = 12, channels = 1, rate = 48000, bits = 16, format = 1;
            while (pos + 8 <= bytes.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
                int len = BitConverter.ToInt32(bytes, pos + 4);
                if (id == "fmt ")
                {
                    format = BitConverter.ToInt16(bytes, pos + 8);
                    channels = BitConverter.ToInt16(bytes, pos + 10);
                    rate = BitConverter.ToInt32(bytes, pos + 12);
                    bits = BitConverter.ToInt16(bytes, pos + 22);
                }
                else if (id == "data")
                {
                    int start = pos + 8;
                    len = Math.Min(len, bytes.Length - start);
                    int bytesPerSample = bits / 8;
                    int frames = len / (bytesPerSample * channels);
                    var mono = new float[frames];
                    for (int i = 0; i < frames; i++)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++)
                        {
                            int o = start + (i * channels + c) * bytesPerSample;
                            sum += format == 3 && bits == 32 ? BitConverter.ToSingle(bytes, o)
                                : bits == 16 ? BitConverter.ToInt16(bytes, o) / 32768f
                                : bits == 32 ? BitConverter.ToInt32(bytes, o) / 2147483648f
                                : (bytes[o] - 128) / 128f;
                        }
                        mono[i] = sum / channels;
                    }
                    return (mono, rate);
                }
                pos += 8 + len + (len & 1);
            }
            throw new InvalidDataException("音声データがありません");
        }
    }
}
