using System;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Rendering;

namespace VTuber.Tracking
{
    // One neural network on the GPU: a square cut out of the picture goes in, one buffer of floats comes out.
    // The commands are recorded once and replayed for every picture, which costs the main thread very little.
    public sealed class MeshModel : IDisposable
    {
        public readonly int Size;
        public readonly int OutputCount;
        public ComputeBuffer Output { get; }
        // A second result that stays on the GPU (the pose heat maps), or null.
        public ComputeBuffer Extra { get; }

        readonly Worker _worker;
        readonly Tensor<float> _input;
        readonly ComputeBuffer _inputBuffer;
        readonly CommandBuffer _commands;
        readonly float _scale, _bias;
        readonly bool _zeroOutside;

        // assemble: turns the network's outputs into the output buffer (and optionally the extra one).
        public MeshModel(string name, int size, Func<FunctionalTensor[], FunctionalTensor[]> assemble, bool signedInput, bool zeroOutside)
        {
            var source = LoadModel(name);
            var graph = new FunctionalGraph();
            var shape = new TensorShape(1, size, size, 3);
            var model = graph.Compile(assemble(Functional.Forward(source, graph.AddInput<float>(shape))));
            Size = size;
            _scale = signedInput ? 2f : 1f;
            _bias = signedInput ? -1f : 0f;
            _zeroOutside = zeroOutside;

            _worker = new Worker(model, BackendType.GPUCompute);
            _input = new Tensor<float>(shape);
            _inputBuffer = ComputeTensorData.Pin(_input).buffer;
            _commands = new CommandBuffer { name = "Tracking " + name };
            _commands.ScheduleWorker(_worker, _input);
            var output = _worker.PeekOutput(0);
            OutputCount = output.shape.length;
            Output = ((ComputeTensorData)output.dataOnBackend).buffer;
            if (model.outputs.Count > 1) Extra = ((ComputeTensorData)_worker.PeekOutput(1).dataOnBackend).buffer;
        }

        public static Model LoadModel(string name)
        {
            var asset = Resources.Load<ModelAsset>("Tracking/" + name);
            if (asset == null) throw new InvalidOperationException("モデルが見つかりません: " + name);
            return ModelLoader.Load(asset);
        }

        // Flattens and joins tensors into one, so that a single read back fetches them all.
        public static FunctionalTensor Join(params FunctionalTensor[] tensors)
        {
            for (int i = 0; i < tensors.Length; i++) tensors[i] = tensors[i].Reshape(new[] { -1 });
            return tensors.Length == 1 ? tensors[0] : Functional.Concat(tensors, 0);
        }

        // For the detectors: boxes, then scores.
        public static FunctionalTensor[] Join2(FunctionalTensor[] outputs) => new[] { Join(outputs[0], outputs[1]) };

        public void Run(MeshPicture picture, in Region region, bool faceGain)
        {
            picture.Crop(_inputBuffer, Size, region, _scale, _bias, _zeroOutside, faceGain);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        public void Dispose()
        {
            _commands.Dispose();
            _worker.Dispose();
            _input.Dispose();
        }
    }
}
