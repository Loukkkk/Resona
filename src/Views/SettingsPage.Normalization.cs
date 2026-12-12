using System;
using Microsoft.UI.Xaml.Controls.Primitives;
using Resona.Models;

namespace Resona.Views;

// Reglage du volume cible de la normalisation (visible seulement si la normalisation est activee).
public sealed partial class SettingsPage
{
    private bool _normalizationTargetHooked;

    private void InitNormalizationTarget(AppSettings settings)
    {
        NormalizationTargetSlider.Value = Math.Clamp(settings.NormalizationTargetLufs,
            Resona.Services.NormalizationService.MinTargetLufs, Resona.Services.NormalizationService.MaxTargetLufs);
        UpdateNormalizationTargetTexts();
        if (!_normalizationTargetHooked)
        {
            _normalizationTargetHooked = true;
            Strings.Current.PropertyChanged += (s, e) => UpdateNormalizationTargetTexts();
        }
    }

    private void UpdateNormalizationTargetTexts()
    {
        bool fr = Strings.Current.IsFr;
        double value = NormalizationTargetSlider.Value;
        NormalizationTargetLabel.Text = fr ? $"Volume cible : {value:0} LUFS" : $"Target loudness: {value:0} LUFS";
        NormalizationTargetHint.Text = fr
            ? "Vers la droite : plus fort. Vers la gauche : plus doux. -14 LUFS par défaut. Au-delà, certains sons peuvent être moins dynamiques."
            : "Right: louder. Left: quieter. Default is -14 LUFS. Above it, some tracks may lose dynamics.";
    }

    private void NormalizationTargetSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        App.Settings.Current.NormalizationTargetLufs = e.NewValue;
        UpdateNormalizationTargetTexts();
        _ = App.Settings.SaveAsync();
        App.MainWindowInstance?.ApplyNormalizationSetting();   // effet immediat sur le son en cours
    }
}
