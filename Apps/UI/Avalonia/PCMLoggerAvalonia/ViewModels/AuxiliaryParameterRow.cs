// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using PcmHacking;

namespace PCMLoggerAvalonia.ViewModels;

/// <summary>
/// One row of the Auxiliary Bus tab: a parameter broadcast on the second bus, the units to show it in, and
/// which bus it needs. Mirrors the WinForms Auxiliary Bus grid (Parameter Name / Units / Bus).
/// </summary>
public sealed class AuxiliaryParameterRow : ObservableObject
{
    private readonly Action<AuxiliaryParameterRow> _unitsChanged;
    private string _selectedUnit;

    public AuxiliaryParameterRow(BusParameter parameter, string? savedUnits, Action<AuxiliaryParameterRow> unitsChanged)
    {
        this.Parameter = parameter;
        _unitsChanged = unitsChanged;

        this.UnitOptions = (parameter.Conversions ?? Enumerable.Empty<Conversion>()).Select(c => c.Units).ToList();
        _selectedUnit = savedUnits != null && this.UnitOptions.Contains(savedUnits)
            ? savedUnits
            : this.UnitOptions.FirstOrDefault() ?? string.Empty;

        // Stated, not enforced: which bus the interface is on is not known until it connects.
        this.BusText = parameter.RequiredBus.HasValue
            ? (parameter.RequiredBus.Value == BusProtocol.Can500k ? "CAN" : "VPW") + " only"
            : string.Empty;

        this.ApplyToParameter();
    }

    public BusParameter Parameter { get; }

    public string Name => this.Parameter.Name;

    public IReadOnlyList<string> UnitOptions { get; }

    public string BusText { get; }

    public string SelectedUnit
    {
        get => _selectedUnit;
        set
        {
            if (value == null || value == _selectedUnit)
            {
                return;
            }

            this.SetProperty(ref _selectedUnit, value);
            this.ApplyToParameter();
            _unitsChanged(this);
        }
    }

    /// <summary>Point the parameter at the chosen conversion, which is what the reader converts with.</summary>
    public void ApplyToParameter()
    {
        this.Parameter.SelectedConversion =
            this.Parameter.Conversions?.FirstOrDefault(c => c.Units == _selectedUnit)
            ?? this.Parameter.Conversions?.FirstOrDefault();
    }
}
