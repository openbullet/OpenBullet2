using OpenBullet2.Native.ViewModels;
using RuriLib.Extensions;
using RuriLib.Functions.Conversion;
using RuriLib.Models.Blocks.Settings;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace OpenBullet2.Native.Controls;

/// <summary>
/// Interaction logic for BlockSettingViewer.xaml
/// </summary>
public partial class ByteArraySettingViewer : UserControl
{
    private ByteArraySettingViewerViewModel? vm;
    private ByteArraySettingViewerViewModel ViewModel => vm
        ?? throw new InvalidOperationException("The setting viewer has not been initialized");

    public BlockSetting Setting
    {
        get => ViewModel.Setting;
        set
        {
            if (value.FixedSetting is not ByteArraySetting)
            {
                throw new Exception("Invalid setting type for this UC");
            }

            vm = new ByteArraySettingViewerViewModel(value);
            DataContext = vm;

            tabControl.SelectedIndex = vm.Mode switch
            {
                SettingInputMode.Variable => 0,
                SettingInputMode.Fixed => 1,
                _ => throw new NotImplementedException()
            };

            buttonTabControl.SelectedIndex = vm.Mode switch
            {
                SettingInputMode.Variable => 0,
                SettingInputMode.Fixed => 1,
                _ => throw new NotImplementedException()
            };
        }
    }

    public ByteArraySettingViewer()
    {
        InitializeComponent();
    }

    // Constant Hex -> Variable
    private void VariableMode(object sender, RoutedEventArgs e)
    {
        ViewModel.Mode = SettingInputMode.Variable;
        tabControl.SelectedIndex = 0;
        buttonTabControl.SelectedIndex = 0;
    }

    // Variable -> Constant B64
    private void B64Mode(object sender, RoutedEventArgs e)
    {
        ViewModel.Mode = SettingInputMode.Fixed;
        tabControl.SelectedIndex = 1;
        buttonTabControl.SelectedIndex = 1;
    }

    private void HexMode(object sender, RoutedEventArgs e)
    {
        ViewModel.Mode = SettingInputMode.Fixed;
        tabControl.SelectedIndex = 2;
        buttonTabControl.SelectedIndex = 2;
    }
}

public class ByteArraySettingViewerViewModel : ViewModelBase
{
    public BlockSetting Setting { get; init; }

    public string Name => Setting.ReadableName;

    public string Description => Setting.Description ?? string.Empty;

    public IEnumerable<string> Suggestions => Utils.Suggestions.GetInputVariableSuggestions(Setting);

    public SettingInputMode Mode
    {
        get => Setting.InputMode;
        set
        {
            Setting.InputMode = value;
            OnPropertyChanged();
        }
    }

    public string VariableName
    {
        get => Setting.InputVariableName ?? string.Empty;
        set
        {
            Setting.InputVariableName = value;
            OnPropertyChanged();
        }
    }

    private bool isInvalid;
    // True when the currently typed value cannot be parsed. Bound in the UI so
    // the user is told the input is invalid instead of failing silently.
    public bool IsInvalid
    {
        get => isInvalid;
        set
        {
            isInvalid = value;
            OnPropertyChanged();
        }
    }

    private string b64Value;
    public string B64Value
    {
        get => b64Value;
        set
        {
            b64Value = value;

            if (string.IsNullOrWhiteSpace(value))
            {
                FixedSetting.Value = Array.Empty<byte>();
                hexValue = string.Empty;
                IsInvalid = false;
            }
            else
            {
                try
                {
                    FixedSetting.Value = Base64Converter.ToByteArray(value);
                    hexValue = HexConverter.ToHexString(FixedSetting.Value);
                    IsInvalid = false;
                }
                catch
                {
                    // Invalid Base64: keep the last valid byte array instead of
                    // corrupting it (a null value later crashes the request with
                    // ArgumentNullException) and flag the input as invalid.
                    IsInvalid = true;
                }
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(HexValue));
        }
    }

    private string hexValue;
    public string HexValue
    {
        get => hexValue;
        set
        {
            hexValue = value;

            if (string.IsNullOrWhiteSpace(value))
            {
                FixedSetting.Value = Array.Empty<byte>();
                b64Value = string.Empty;
                IsInvalid = false;
            }
            else
            {
                try
                {
                    FixedSetting.Value = HexConverter.ToByteArray(value, false);
                    b64Value = Base64Converter.ToBase64String(FixedSetting.Value);
                    IsInvalid = false;
                }
                catch
                {
                    // Invalid hex: keep the last valid byte array instead of
                    // corrupting it (a null value later crashes the request with
                    // ArgumentNullException) and flag the input as invalid.
                    IsInvalid = true;
                }
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(B64Value));
        }
    }

    public ByteArraySettingViewerViewModel(BlockSetting setting)
    {
        Setting = setting;

        // A ByteArray setting must never hold a null value, otherwise the request
        // handlers throw ArgumentNullException when building the content.
        FixedSetting.Value ??= Array.Empty<byte>();

        b64Value = Base64Converter.ToBase64String(FixedSetting.Value);
        hexValue = HexConverter.ToHexString(FixedSetting.Value);
    }

    private ByteArraySetting FixedSetting => (ByteArraySetting)Setting.FixedSetting!;
}
