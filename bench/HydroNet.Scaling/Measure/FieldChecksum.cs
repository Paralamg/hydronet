using System.Buffers.Binary;
using System.Security.Cryptography;
using HydroNet.Models.Pipes;
using HydroNet.Network;

namespace HydroNet.Scaling.Measure;

/// <summary>Контрольная сумма расчётных полей графа для побитового сравнения расчётов.</summary>
public static class FieldChecksum
{
    /// <summary>
    /// SHA-256 сырых битов давления и массового расхода узлов, начала и конца дуг и профилей труб в порядке Id.
    /// </summary>
    /// <param name="graph">Граф с моделями у всех узлов и дуг.</param>
    /// <returns>Шестнадцатеричная строка хеша.</returns>
    /// <remarks>Порядок: узлы по Id (p, G), дуги по Id (p и G начала, p и G конца, затем p и G точек профиля трубы).</remarks>
    public static string Of(Graph graph)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[8];
        void Add(double value)
        {
            BinaryPrimitives.WriteInt64LittleEndian(buffer, BitConverter.DoubleToInt64Bits(value));
            hash.AppendData(buffer);
        }

        foreach (var node in graph.Nodes.OrderBy(node => node.Id))
        {
            var flow = node.Model!.CalcFlow;
            Add(flow.Pressure);
            Add(flow.MassFlowRate);
        }

        foreach (var arc in graph.Arcs.OrderBy(arc => arc.Id))
        {
            var model = arc.Model!;
            Add(model.InletFlow.Pressure);
            Add(model.InletFlow.MassFlowRate);
            Add(model.OutletFlow.Pressure);
            Add(model.OutletFlow.MassFlowRate);
            if (model is PipeModel { HasProfile: true } pipe)
            {
                foreach (var p in pipe.ProfilePressures)
                    Add(p);
                foreach (var g in pipe.ProfilePointFlows)
                    Add(g);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
