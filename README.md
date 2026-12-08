# HydroNet

[English](#english) · [Русский](#русский)

## English

HydroNet is a C# solver under development for steady-state and transient flow in pipeline networks. It uses a modified Global Gradient Method (GGM) to compute nodal pressures and flow rates.

Each pipe, pump, and valve provides its own hydraulic equations. The solver combines them with the nodal flow balances. During transient simulations, long pipes use the method of characteristics with separate inlet and outlet flow rates. Short pipes and lumped components use steady-state equations within the same time step.

The initial focus is a CPU implementation with analytical derivatives, sparse linear systems, and validation against analytical solutions and reference cases.

## Русский

HydroNet — разрабатываемый на C# решатель для стационарных и нестационарных расчётов трубопроводных сетей. Давления в узлах и расходы определяются модифицированным методом глобального градиента (МГГ).

Трубы, насосы и клапаны задают собственные гидравлические уравнения. Решатель объединяет их с балансами расходов в узлах. При нестационарном расчёте длинные трубы моделируются методом характеристик с отдельными расходами на входе и выходе. Короткие трубы и сосредоточенные объекты рассчитываются по стационарным уравнениям в рамках того же шага по времени.

На первом этапе разрабатывается реализация для CPU с аналитическими производными, разреженными системами линейных уравнений и проверкой по аналитическим решениям и эталонным задачам.