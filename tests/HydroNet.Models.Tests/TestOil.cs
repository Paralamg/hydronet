using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Network;

namespace HydroNet.Models.Tests;

// Независимое заполнение для автономной гидравлики с несжимаемой нефтью (850 кг/м³).
internal sealed class TestOil
{
    private readonly OilPropertiesModel _model;
    public OilMixture Mixture { get; }

    public TestOil(double viscosity)
    {
        var oil = new OilPassport(1, 1, 850, 101325, null, new ViscosityData.Constant(viscosity), 2000, 260, 100);
        Mixture = new OilMixture([(oil, 1)]);
        _model = new OilPropertiesModel([oil]);
    }

    public Flow At(double pressure, double massFlow) => new Flow(pressure, massFlow, 300, Mixture).Bind(_model);

    public void Fill(Graph graph)
    {
        var reference = graph.Nodes.First(n => n.Model!.BorderType == NodeBorderType.Pressure).Model!.Flow.Pressure;
        foreach (var node in graph.Nodes)
        {
            var condition = node.Model!.Flow;
            node.Model.CalcFlow = At(condition.Pressure == 0 ? reference : condition.Pressure, condition.MassFlowRate);
        }

        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            model.InletFlow = At(arc.Start.Model!.CalcFlow.Pressure, model.InletFlow.MassFlowRate);
            model.OutletFlow = At(arc.End.Model!.CalcFlow.Pressure, model.OutletFlow.MassFlowRate);
        }
    }
}
