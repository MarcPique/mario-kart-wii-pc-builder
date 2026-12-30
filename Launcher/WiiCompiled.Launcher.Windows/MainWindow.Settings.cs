using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using WiiCompiled.Setup.Common;

namespace WiiCompiled.Launcher.Windows;

public partial class MainWindow
{
    private bool _audioSettingsLoading;
    private bool _audioSettingsDirty;
    private string? _audioSettingsConfigPath;
    private bool _audioSettingsLegacyPortable;
    private RuntimeConfiguration.AudioSettings _originalAudioSettings = new();

    private void LoadAudioSettingsForCurrentInstall()
    {
        var currentConfigPath = RuntimeConfiguration.ResolveConfigPath(
            string.IsNullOrWhiteSpace(_installRoot) ? null : _installRoot);
        var isLegacyPortable = _portableDataRoot is not null;
        var legacyConfigKnown = !isLegacyPortable;
        string? legacyConfigReason = null;
        if (isLegacyPortable && RuntimeConfiguration.TryResolveLegacyPortableConfigPath(
                _installRoot, out var legacyConfigPath, out legacyConfigReason))
        {
            currentConfigPath = legacyConfigPath;
            legacyConfigKnown = true;
        }
        var editingBlocked = isLegacyPortable && !legacyConfigKnown;
        if (editingBlocked)
            currentConfigPath = string.Empty;
        var targetChanged = !string.Equals(
            _audioSettingsConfigPath, currentConfigPath, StringComparison.OrdinalIgnoreCase)
            || _audioSettingsLegacyPortable != editingBlocked;

        if (!targetChanged && _audioSettingsConfigPath is not null)
        {
            ConfigPathText.Text = string.IsNullOrWhiteSpace(_audioSettingsConfigPath)
                ? "Configuration path not verified for this installation."
                : _audioSettingsConfigPath;
            return;
        }

        if (_audioSettingsDirty)
        {
            var choice = MessageBox.Show(this,
                "The selected installation uses a different configuration file. Discard the unsaved audio edits and load the new installation's settings?",
                "Unsaved audio settings", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (choice != MessageBoxResult.Yes)
            {
                AudioSettingsStatus.Text = "Unsaved edits were kept. Save or discard them before loading another installation's settings.";
                return;
            }
        }

        _audioSettingsLoading = true;
        try
        {
            _audioSettingsConfigPath = currentConfigPath;
            _audioSettingsLegacyPortable = editingBlocked;
            if (editingBlocked)
            {
                AudioSettingsCard.IsEnabled = false;
                SaveAudioSettingsButton.IsEnabled = false;
                DiscardAudioSettingsButton.IsEnabled = false;
                AudioSettingsStatus.Text = legacyConfigReason ?? "The legacy Config.toml location could not be identified. No configuration file was opened or created.";
                _audioSettingsDirty = false;
                return;
            }

            var settings = RuntimeConfiguration.ReadAudioSettings(currentConfigPath);
            _originalAudioSettings = settings;
            AudioSettingsCard.IsEnabled = true;

            MasterVolumeSlider.Value = settings.MasterVolume * 100.0;
            MusicVolumeSlider.Value = settings.MusicVolume * 100.0;
            SoundEffectsVolumeSlider.Value = settings.SoundEffectsVolume * 100.0;
            UiVolumeSlider.Value = settings.UiVolume * 100.0;
            VoicesVolumeSlider.Value = settings.VoicesVolume * 100.0;
            AudioMutedCheckBox.IsChecked = settings.Muted;
            AudioMixWorkerCheckBox.IsChecked = settings.MixWorker;
            AudioAttenuationCheckBox.IsChecked = settings.AttenuateMusicWhenMediaPlays;

            UpdateAudioVolumeLabels();
            _audioSettingsDirty = false;
            SaveAudioSettingsButton.IsEnabled = false;
            DiscardAudioSettingsButton.IsEnabled = false;
            ConfigPathText.Text = currentConfigPath;
            AudioSettingsStatus.Text = File.Exists(currentConfigPath)
                ? "Loaded the existing runtime settings. Unsaved changes stay in this page until you save them. Saved changes take effect on the next game launch."
                : "No Config.toml exists yet. Runtime defaults are shown; the file will be created only when you save. Changes take effect on the next game launch.";
        }
        catch (Exception ex)
        {
            AudioSettingsCard.IsEnabled = false;
            SaveAudioSettingsButton.IsEnabled = false;
            DiscardAudioSettingsButton.IsEnabled = false;
            AudioSettingsStatus.Text = "Could not load audio settings: " + ex.Message;
            Log("Could not load audio settings: " + ex);
        }
        finally
        {
            _audioSettingsLoading = false;
        }
    }

    private void AudioSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_audioSettingsLoading || !IsInitialized)
            return;

        UpdateAudioVolumeLabels();
        MarkAudioSettingsDirty();
    }

    private void AudioOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_audioSettingsLoading && IsInitialized)
            MarkAudioSettingsDirty();
    }

    private void UpdateAudioVolumeLabels()
    {
        MasterVolumeValue.Text = $"{Math.Round(MasterVolumeSlider.Value):0}%";
        MusicVolumeValue.Text = $"{Math.Round(MusicVolumeSlider.Value):0}%";
        SoundEffectsVolumeValue.Text = $"{Math.Round(SoundEffectsVolumeSlider.Value):0}%";
        UiVolumeValue.Text = $"{Math.Round(UiVolumeSlider.Value):0}%";
        VoicesVolumeValue.Text = $"{Math.Round(VoicesVolumeSlider.Value):0}%";
    }

    private void MarkAudioSettingsDirty()
    {
        _audioSettingsDirty = true;
        SaveAudioSettingsButton.IsEnabled = true;
        DiscardAudioSettingsButton.IsEnabled = true;
        AudioSettingsStatus.Text = "Unsaved audio changes. Save to write them to Config.toml, or discard to restore the loaded values.";
    }

    private void SaveAudioSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_audioSettingsLegacyPortable || string.IsNullOrWhiteSpace(_audioSettingsConfigPath))
            return;

        var settings = new RuntimeConfiguration.AudioSettings(
            (float)(MasterVolumeSlider.Value / 100.0),
            (float)(MusicVolumeSlider.Value / 100.0),
            (float)(SoundEffectsVolumeSlider.Value / 100.0),
            (float)(UiVolumeSlider.Value / 100.0),
            (float)(VoicesVolumeSlider.Value / 100.0),
            AudioMutedCheckBox.IsChecked == true,
            AudioMixWorkerCheckBox.IsChecked == true,
            AudioAttenuationCheckBox.IsChecked == true);

        if (!RuntimeConfiguration.TrySaveAudioSettings(_audioSettingsConfigPath, settings, out var error))
        {
            AudioSettingsStatus.Text = "Save failed. Your edits are still on screen: " + error;
            Log("Could not save audio settings: " + error);
            MessageBox.Show(this,
                "The audio settings could not be saved. The existing Config.toml was left unchanged when validation or writing failed.\n\n" + error,
                "Audio settings not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _originalAudioSettings = settings;
        _audioSettingsDirty = false;
        SaveAudioSettingsButton.IsEnabled = false;
        DiscardAudioSettingsButton.IsEnabled = false;
        AudioSettingsStatus.Text = "Audio settings saved safely. They will take effect the next time the game starts.";
        ConfigPathText.Text = _audioSettingsConfigPath;
        Log("Saved audio settings to " + _audioSettingsConfigPath);
    }

    private void DiscardAudioSettings_Click(object sender, RoutedEventArgs e)
    {
        _audioSettingsLoading = true;
        try
        {
            MasterVolumeSlider.Value = _originalAudioSettings.MasterVolume * 100.0;
            MusicVolumeSlider.Value = _originalAudioSettings.MusicVolume * 100.0;
            SoundEffectsVolumeSlider.Value = _originalAudioSettings.SoundEffectsVolume * 100.0;
            UiVolumeSlider.Value = _originalAudioSettings.UiVolume * 100.0;
            VoicesVolumeSlider.Value = _originalAudioSettings.VoicesVolume * 100.0;
            AudioMutedCheckBox.IsChecked = _originalAudioSettings.Muted;
            AudioMixWorkerCheckBox.IsChecked = _originalAudioSettings.MixWorker;
            AudioAttenuationCheckBox.IsChecked = _originalAudioSettings.AttenuateMusicWhenMediaPlays;
            UpdateAudioVolumeLabels();
            _audioSettingsDirty = false;
            SaveAudioSettingsButton.IsEnabled = false;
            DiscardAudioSettingsButton.IsEnabled = false;
            AudioSettingsStatus.Text = "Unsaved changes discarded. The values loaded from Config.toml have been restored.";
        }
        finally
        {
            _audioSettingsLoading = false;
        }
    }
}
