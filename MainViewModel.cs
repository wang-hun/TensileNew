using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using Newtonsoft.Json;
using NLog;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TensileNeW.Models;
using TensileNeW.Services;
using TensileNeW.Tools;

namespace TensileNeW;

public sealed class MainViewModel : ObservableObject
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private readonly Dictionary<string, PLCVariable> _variables;
    private readonly PLCVariable _cameraBrandVariable = new() { Name = "相机品牌", Address = "—", DataType = "文本" };
    private readonly PLCVariable _cameraModelVariable = new() { Name = "相机型号", Address = "—", DataType = "文本" };
    private readonly string _startupLanguage;
    private string _currentPage = "Home";
    private string _trialSerialNumber = SNModel.GetSn();
    private RecipeModel? _selectedRecipe;

    public event Action<string>? RecipeWritten;

    private CameraDeviceDescriptor? _selectedCameraDevice;

    public MainViewModel(IReadOnlyList<CameraDeviceDescriptor>? cameraDevices = null)
    {
        DataAqc.EnsureInitialized();
        RAM.EnsureValidSettings();

        _variables = DataAqc.PLCVariables.ToDictionary(x => x.Name);
        Recipes = RAM.GetRuntimeRecipes();
        CameraDevices = cameraDevices ?? [];
        LoadItems = DataAqc.loadModels;
        PlcVariables = DataAqc.PLCVariables;
        VariableDisplayItems = new BindingList<PLCVariable>(PlcVariables.ToList());
        VariableDisplayItems.Add(_cameraBrandVariable);
        VariableDisplayItems.Add(_cameraModelVariable);
        _startupLanguage = RAM.SettingModel.Language;

        SNModel.LoadSN();
        _trialSerialNumber = SNModel.GetSn();

        DataAqc.LoadDataBatchChanged += _ => OnPropertyChanged(nameof(ChartPolylinePoints));
        DataAqc.ChartCleared += () => OnPropertyChanged(nameof(ChartPolylinePoints));
        RAM.Changed += OnRecipeChanged;
        Recipes.ListChanged += Recipes_ListChanged;
        AttachRecipeHandlers();
        SelectedRecipe = FindStartupRecipe();
        SelectedCameraDevice = CameraDevices.FirstOrDefault(device =>
            string.Equals(device.Id, Setting.CameraDeviceId, StringComparison.Ordinal));
    }

    public BindingList<RecipeModel> Recipes { get; }
    public IReadOnlyList<CameraDeviceDescriptor> CameraDevices { get; }
    public BindingList<Loadmodel> LoadItems { get; }
    public BindingList<PLCVariable> PlcVariables { get; }
    public BindingList<PLCVariable> VariableDisplayItems { get; }
    public IReadOnlyList<ColorScheme> ColorSchemes => ThemeManager.Schemes;
    public SettingModel Setting => RAM.SettingModel;

    public void SetCameraIdentity(string brand, string? model)
    {
        _cameraBrandVariable.CurrentValue = string.IsNullOrWhiteSpace(brand) ? "未配置" : brand;
        _cameraModelVariable.CurrentValue = string.IsNullOrWhiteSpace(model) ? "未发现" : model;
    }
    public bool IsEnglish => string.Equals(Setting.Language, "EN", StringComparison.OrdinalIgnoreCase);
    public bool IsTrialPackage => RAM.IsTrial;
    public int TrialStartupCount => RAM.TrialStartupCount;
    public int TrialDataSaveCount => RAM.TrialDataSaveCount;
    public string TrialDataSaveCountText => $"{RAM.TrialDataSaveCount}/{RAM.TrialDataSaveLimit}";
    public string AnnotationTooltip
    {
        get
        {
            string name = Setting.AnnotationName?.Trim() ?? string.Empty;
            string content = Setting.AnnotationContent?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(name) && string.IsNullOrEmpty(content)
                ? "当前无批注"
                : $"当前批注为{Environment.NewLine}{name}{Environment.NewLine}{content}";
        }
    }
    public string TrialPackageVersionText
    {
        get
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string assemblyName = assembly.GetName().Name ?? "ECS";
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString()
                ?? string.Empty;
            return $"当前版本：{assemblyName} {version}{(RAM.IsTrial ? "-试用版" : string.Empty)}";
        }
    }
    public string[] Languages { get; } = ["CN", "EN"];
    public string[] LanguageDisplayItems { get; } = ["中文", "英语"];
    public string[] RuntimeDataSavePolicyItems { get; } =
    [
        SettingModel.RuntimeDataSaveAlwaysYes,
        SettingModel.RuntimeDataSaveAskEveryTime,
        SettingModel.RuntimeDataSaveAlwaysNo
    ];
    public string[] RuntimeDataDeletePolicyItems { get; } =
    [
        SettingModel.RuntimeDataDeleteAlwaysYes,
        SettingModel.RuntimeDataDeleteAskEveryTime,
        SettingModel.RuntimeDataDeleteAlwaysNo
    ];
    public string[] AutoSavePolicyItems { get; } =
    [
        SettingModel.AutoSaveAlwaysYes,
        SettingModel.AutoSaveAskEveryTime,
        SettingModel.AutoSaveAlwaysNo
    ];

    public void RefreshTrialPackageInfo()
    {
        OnPropertyChanged(nameof(TrialStartupCount));
        OnPropertyChanged(nameof(TrialDataSaveCount));
        OnPropertyChanged(nameof(TrialDataSaveCountText));
    }

    public void RefreshAnnotationInfo()
    {
        OnPropertyChanged(nameof(AnnotationTooltip));
    }

    public string SelectedLanguageDisplay
    {
        get => string.Equals(Setting.Language, "EN", StringComparison.OrdinalIgnoreCase) ? "英语" : "中文";
        set
        {
            string code = value == "英语" ? "EN" : "CN";
            if (!string.Equals(Setting.Language, code, StringComparison.OrdinalIgnoreCase))
            {
                Setting.Language = code;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelectedRecipeEditable => SelectedRecipe is { IsBuiltInRecipe: false };
    public bool IsSelectedRecipeReadOnly => SelectedRecipe is { IsBuiltInRecipe: true } || SelectedRecipe == null;
    public string SelectedRecipeEditHint => SelectedRecipe switch
    {
        { IsBuiltInRecipe: true } => "默认配置 不允许修改及删除。",
        _ => string.Empty
    };

    public string CurrentPage
    {
        get => _currentPage;
        set => SetProperty(ref _currentPage, value);
    }

    public string TrialSerialNumber
    {
        get => _trialSerialNumber;
        set
        {
            if (!SetProperty(ref _trialSerialNumber, value))
            {
                return;
            }

            if (int.TryParse(value, out int sn) && sn > 0)
            {
                SNModel.SN = sn;
            }
        }
    }

    public string CurrentSn => SNModel.GetSn();

    public RecipeModel? SelectedRecipe
    {
        get => _selectedRecipe;
        set
        {
            if (!SetProperty(ref _selectedRecipe, value))
            {
                return;
            }

            _activeStageRecipe = null;
            OnPropertyChanged(nameof(DisplayedRecipe));

            if (value == null)
            {
                TrialDataStore.SetCurrentRecipe(null);
                OnPropertyChanged(nameof(IsSelectedRecipeEditable));
                OnPropertyChanged(nameof(IsSelectedRecipeReadOnly));
                OnPropertyChanged(nameof(SelectedRecipeEditHint));
                return;
            }

            RAM.SettingModel.CurRecipeModel = value;
            TrialDataStore.SetCurrentRecipe(value);
            OnPropertyChanged(nameof(Setting));
            OnPropertyChanged(nameof(IsSelectedRecipeEditable));
            OnPropertyChanged(nameof(IsSelectedRecipeReadOnly));
            OnPropertyChanged(nameof(SelectedRecipeEditHint));
            RAM.ChangedIndex(Recipes.IndexOf(value));
        }
    }

    private RecipeModel? _activeStageRecipe;

    public RecipeModel? DisplayedRecipe => _activeStageRecipe ?? SelectedRecipe;

    public void DisplayRecipeStage(RecipeStageParameters? parameters)
    {
        _activeStageRecipe = parameters == null || SelectedRecipe == null ? null : SelectedRecipe.CloneForUser();
        if (_activeStageRecipe != null && parameters != null)
        {
            _activeStageRecipe.StrokeStampingForce = parameters.StrokeStampingForce;
            _activeStageRecipe.ClosedLoopStampingForce = parameters.ClosedLoopStampingForce;
            _activeStageRecipe.ShutdownDelay = parameters.ShutdownDelay;
            _activeStageRecipe.ShutdownRatio = parameters.ShutdownRatio;
            _activeStageRecipe.Speed = parameters.Speed;
            _activeStageRecipe.TensileDistanceLimit = parameters.TensileDistanceLimit;
            _activeStageRecipe.TensileForceLimit = parameters.TensileForceLimit;
        }

        OnPropertyChanged(nameof(DisplayedRecipe));
    }

    public void DisplayRecipeSpeed(float? speed)
    {
        _activeStageRecipe = speed.HasValue && SelectedRecipe != null ? SelectedRecipe.CloneForUser() : null;
        if (_activeStageRecipe != null && speed.HasValue)
        {
            _activeStageRecipe.Speed = speed.Value;
        }

        OnPropertyChanged(nameof(DisplayedRecipe));
    }

    public CameraDeviceDescriptor? SelectedCameraDevice
    {
        get => _selectedCameraDevice;
        set
        {
            if (!SetProperty(ref _selectedCameraDevice, value))
            {
                return;
            }

            Setting.CameraDeviceId = value?.Id ?? string.Empty;
            Setting.CameraDeviceName = value?.Name ?? string.Empty;
            OnPropertyChanged(nameof(Setting));
        }
    }

    public PLCVariable Variable(string name) => _variables[name];

    public string ChartPolylinePoints
    {
        get
        {
            if (LoadItems.Count == 0)
            {
                return string.Empty;
            }

            var items = LoadItems.TakeLast(1000).ToList();
            if (items.Count == 0)
            {
                return string.Empty;
            }

            float minX = items.Min(x => x.RealDistance);
            float maxX = items.Max(x => x.RealDistance);
            float minY = items.Min(x => x.RealForce);
            float maxY = items.Max(x => x.RealForce);
            float xRange = Math.Max(maxX - minX, 1f);
            float yRange = Math.Max(maxY - minY, 1f);

            return string.Join(" ", items.Select(item =>
            {
                double x = ((item.RealDistance - minX) / xRange) * 960 + 20;
                double y = 360 - ((item.RealForce - minY) / yRange) * 320;
                return $"{x:F1},{y:F1}";
            }));
        }
    }

    public async Task PulseAsync(string variableName)
    {
        await SetBoolAsync(variableName, true);
        await Task.Delay(100);
        await SetBoolAsync(variableName, false);
    }

    public async Task<bool> TryPulseAsync(string variableName)
    {
        bool asserted = false;
        try
        {
            await Task.Run(() =>
            {
                if (!IsPlcConnected())
                {
                    throw new InvalidOperationException("PLC未连接");
                }

                DataAqc.plc.WriteBool(Address(variableName), true);
            });
            asserted = true;
            await Task.Delay(100);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "控制指令 {0} 写入失败", variableName);
            return false;
        }
        finally
        {
            if (asserted)
            {
                try
                {
                    await Task.Run(() => DataAqc.plc.WriteBool(Address(variableName), false));
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "控制指令 {0} 释放失败", variableName);
                    asserted = false;
                }
            }
        }

        return asserted;
    }

    public async Task PulseExclusiveAsync(string variableName, string oppositeVariableName)
    {
        await SetBoolAsync(oppositeVariableName, false);
        await PulseAsync(variableName);
    }

    public Task SetBoolAsync(string variableName, bool value)
    {
        return Task.Run(() =>
        {
            try
            {
                if (!IsPlcConnected())
                {
                    throw new InvalidOperationException("PLC未连接");
                }

                DataAqc.plc.WriteBool(Address(variableName), value);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        });
    }

    public Task SetStrokeStampingAsync(bool value)
    {
        return Task.Run(() =>
        {
            try
            {
                if (!IsPlcConnected())
                {
                    throw new InvalidOperationException("PLC未连接");
                }

                ushort strokeAddress = DataAqc.UseM45ForStrokeStamping
                    ? (ushort)ModbusAddressHelper.ConvertToModbusAddresss("M45").HexAddress
                    : Address("冲程压边");
                DataAqc.plc.WriteBool(strokeAddress, value);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        });
    }

    public async Task<bool> WriteRecipeAsync(RecipeStageParameters? stageParameters = null)
    {
        var recipe = SelectedRecipe;
        if (recipe == null)
        {
            return false;
        }

        RecipeModel writeRecipe = recipe;
        if (stageParameters != null)
        {
            writeRecipe = recipe.CloneForUser();
            writeRecipe.StrokeStampingForce = stageParameters.StrokeStampingForce;
            writeRecipe.ClosedLoopStampingForce = stageParameters.ClosedLoopStampingForce;
            writeRecipe.ShutdownDelay = stageParameters.ShutdownDelay;
            writeRecipe.ShutdownRatio = stageParameters.ShutdownRatio;
            writeRecipe.Speed = stageParameters.Speed;
            writeRecipe.TensileDistanceLimit = stageParameters.TensileDistanceLimit;
            writeRecipe.TensileForceLimit = stageParameters.TensileForceLimit;
            recipe = writeRecipe;
        }

        try
        {
            if (!IsPlcConnected())
            {
                return false;
            }

            Logger.Info($"开始写入配方<{recipe.RecipeName}>数据....");
            bool verified = await Task.Run(() =>
            {
                try
                {
                    DataAqc.plc.WriteFloat(Address("冲程压边力设定"), recipe.StrokeStampingForce);
                    DataAqc.plc.WriteFloat(Address("闭环压边力设定"), recipe.ClosedLoopStampingForce);
                    DataAqc.plc.WriteFloat(Address("速度设定"), recipe.Speed);
                    DataAqc.plc.WriteFloat(Address("拉伸位移上限"), recipe.TensileDistanceLimit);
                    if (recipe.TensileForceLimit > 0f)
                    {
                        DataAqc.plc.WriteFloat(Address("拉伸力上限"), recipe.TensileForceLimit);
                    }
                    DataAqc.plc.WriteFloat(Address("停机比例设定"), recipe.ShutdownRatio);
                    DataAqc.plc.WriteUShort(Address("停机延时设定"), recipe.ShutdownDelay);
                    return VerifyRecipeWritten(writeRecipe);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                    throw;
                }
            });
            return verified;
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            return false;
        }
    }

    public async Task<bool> WriteSpeedAsync(float speed)
    {
        if (!float.IsFinite(speed) || speed <= 0f || !IsPlcConnected())
        {
            return false;
        }

        try
        {
            return await Task.Run(() =>
            {
                DataAqc.plc.WriteFloat(Address("速度设定"), speed);
                return NearlyEqual(DataAqc.plc.ReadFloat(Address("速度设定")), speed, 0.001f);
            });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "速度设定写入失败：{0}", speed);
            return false;
        }
    }

    public async Task<bool> RefreshRecipeParametersAsync()
    {
        if (!IsPlcConnected())
        {
            return false;
        }

        try
        {
            float[] values = await Task.Run(() =>
                DataAqc.plc.ReadFloats(Address("冲程压边力设定"), 16));

            _variables["冲程压边力设定"].CurrentValue = values[0].ToString("F3");
            _variables["闭环压边力设定"].CurrentValue = values[1].ToString("F3");
            _variables["速度设定"].CurrentValue = values[2].ToString("F3");
            _variables["拉伸位移上限"].CurrentValue = values[6].ToString("F3");
            _variables["停机比例设定"].CurrentValue = values[8].ToString("F3");
            _variables["拉伸力上限"].CurrentValue = values[9].ToString("F3");
            _variables["停机延时设定"].CurrentValue =
                ((ushort)(BitConverter.SingleToInt32Bits(values[5]) & 0xFFFF)).ToString();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "二段速切换后读取配方参数失败");
            return false;
        }
    }

    public bool AddRecipe(string name, RecipeModel? templateRecipe = null)
    {
        name = name.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (Recipes.Any(x => x.RecipeName == name))
        {
            return false;
        }

        var recipe = templateRecipe?.CloneForUser() ?? RecipeModel.CreateDefault(name);
        recipe.RecipeName = name;
        recipe.IsBuiltInRecipe = false;
        Recipes.Add(recipe);
        SelectedRecipe = recipe;
        SaveSettings();
        TrialDataStore.RecordRecipeVersion(recipe);
        return true;
    }
    public bool UpdateRecipe(RecipeModel existingRecipe, RecipeModel updatedRecipe)
    {
        if (existingRecipe.IsBuiltInRecipe || !Recipes.Contains(existingRecipe))
        {
            return false;
        }

        string name = updatedRecipe.RecipeName.Trim();
        if (string.IsNullOrEmpty(name) || Recipes.Any(recipe =>
                !ReferenceEquals(recipe, existingRecipe) &&
                string.Equals(recipe.RecipeName, name, StringComparison.Ordinal)))
        {
            return false;
        }

        ApplyRecipeValues(existingRecipe, updatedRecipe, name);
        SaveSettings();
        TrialDataStore.RecordRecipeVersion(existingRecipe);
        return true;
    }

    public bool ReplaceRecipe(string name, RecipeModel? replacement)
    {
        RecipeModel? existingRecipe = Recipes.FirstOrDefault(recipe =>
            string.Equals(recipe.RecipeName, name.Trim(), StringComparison.Ordinal));
        if (existingRecipe is null || existingRecipe.IsBuiltInRecipe)
        {
            return false;
        }

        replacement ??= RecipeModel.CreateDefault(existingRecipe.RecipeName);
        ApplyRecipeValues(existingRecipe, replacement, existingRecipe.RecipeName);
        SelectedRecipe = existingRecipe;
        SaveSettings();
        TrialDataStore.RecordRecipeVersion(existingRecipe);
        return true;
    }

    private static void ApplyRecipeValues(RecipeModel target, RecipeModel source, string name)
    {
        target.RecipeName = name;
        target.StrokeStampingForce = source.StrokeStampingForce;
        target.ClosedLoopStampingForce = source.ClosedLoopStampingForce;
        target.ShutdownDelay = source.ShutdownDelay;
        target.ShutdownRatio = source.ShutdownRatio;
        target.Speed = source.Speed;
        target.TensileDistanceLimit = source.TensileDistanceLimit;
        target.TensileForceLimit = source.TensileForceLimit;
        target.IsTwoStageSpeed = source.IsTwoStageSpeed;
        target.TwoStageSwitchDistance = source.TwoStageSwitchDistance;
        target.SecondStageSpeed = source.SecondStageSpeed;
        target.FirstStageParameters = source.FirstStageParameters?.Clone();
        target.SecondStageParameters = source.SecondStageParameters?.Clone();
    }

    public void DeleteRecipe()
    {
        if (SelectedRecipe == null || SelectedRecipe.IsBuiltInRecipe)
        {
            return;
        }

        int selectedIndex = Recipes.IndexOf(SelectedRecipe);
        if (selectedIndex < 0)
        {
            SelectedRecipe = null;
            return;
        }

        RecipeModel deletedRecipe = SelectedRecipe;
        Recipes.RemoveAt(selectedIndex);
        TrialDataStore.RecordRecipeDeleted(deletedRecipe);

        if (Recipes.Count == 0)
        {
            SelectedRecipe = null;
        }
        else if (selectedIndex > 0)
        {
            SelectedRecipe = Recipes[selectedIndex - 1];
        }
        else
        {
            SelectedRecipe = Recipes[0];
        }

        SaveSettings();
    }
    public void SaveSettings()
    {
        RAM.SettingModel.RecipeModelS = new BindingList<RecipeModel>(Recipes.Where(recipe => !recipe.IsBuiltInRecipe).Select(recipe => recipe.CloneForUser()).ToList());
        RAM.SaveSettingModel();
    }

    public void SaveSettingsAndApplyLanguage()
    {
        SaveSettings();
        TrialDataStore.RecordRecipeVersion(SelectedRecipe);
        if (!string.Equals(_startupLanguage, Setting.Language, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("语言已切换，软件即将关闭 !", "TensileNeW");
            Environment.Exit(0);
        }
    }

    public bool SaveDataAs()
    {
        string recipeName = SelectedRecipe?.RecipeName ?? "NoRecipe";
        var dialog = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            InitialDirectory = RAM.SettingModel.ExcelFolderPath,
            FileName = $"{SNModel.GetSn()}_{recipeName}_{DateTime.Now:yyyyMMddHHmmss}"
        };

        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        SaveDataToFile(dialog.FileName, DataAqc.loadModels.ToList());
        return true;
    }

    public void SaveDataToFile(string fileName, IReadOnlyList<Loadmodel> points)
    {
        using var exporter = new ExcelExporter_EPPlus();
        exporter.CreateSheet("Orders")
            .SetHeader(new[] { "序号", "位移(mm)", "力(kN)", "压边(kN)", "时间(s)" })
            .AddData(points, o => new object[] { o.Index, o.RealDistance, o.RealForce, o.RealPress, o.Time })
            .SaveToFile(fileName);
    }

    public void AdvanceTrialSerialNumber()
    {
        SNModel.WriteSN();
        OnPropertyChanged(nameof(CurrentSn));
        TrialSerialNumber = SNModel.GetSn();
    }

    public void ResetTrialSerialNumber()
    {
        SNModel.ResetSN();
        OnPropertyChanged(nameof(CurrentSn));
        TrialSerialNumber = SNModel.GetSn();
    }

    public static void StopConsumers()
    {
        DataAqc._cts.Cancel();
    }

    private static ushort Address(string variableName)
    {
        DataAqc.EnsureInitialized();
        var variable = DataAqc.PLCVariables.First(t => t.Name == variableName);
        return (ushort)ModbusAddressHelper.ConvertToModbusAddresss(variable.Address).HexAddress;
    }

    private async void OnRecipeChanged(int index)
    {
        if (bool.TryParse(DataAqc.plc?.ConnectState, out bool connected) && connected)
        {
            if (await WriteRecipeAsync() && SelectedRecipe != null)
            {
                RecipeWritten?.Invoke(SelectedRecipe.RecipeName);
            }
        }
    }

    private RecipeModel? FindStartupRecipe()
    {
        var current = RAM.SettingModel.CurRecipeModel;
        return Recipes.FirstOrDefault(recipe => string.Equals(recipe.RecipeName, current?.RecipeName, StringComparison.Ordinal))
            ?? Recipes.FirstOrDefault();
    }

    private void Recipes_ListChanged(object? sender, ListChangedEventArgs e)
    {
        AttachRecipeHandlers();
        OnPropertyChanged(nameof(IsSelectedRecipeEditable));
        OnPropertyChanged(nameof(IsSelectedRecipeReadOnly));
        OnPropertyChanged(nameof(SelectedRecipeEditHint));
        SaveSettings();
    }

    private void AttachRecipeHandlers()
    {
        foreach (var recipe in Recipes)
        {
            recipe.PropertyChanged -= Recipe_PropertyChanged;
            recipe.PropertyChanged += Recipe_PropertyChanged;
        }
    }

    private void Recipe_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SaveSettings();
    }

    private static bool VerifyRecipeWritten(RecipeModel recipe)
    {
        const float tolerance = 0.01f;

        return NearlyEqual(DataAqc.plc.ReadFloat(Address("冲程压边力设定")), recipe.StrokeStampingForce, tolerance)
            && NearlyEqual(DataAqc.plc.ReadFloat(Address("闭环压边力设定")), recipe.ClosedLoopStampingForce, tolerance)
            && NearlyEqual(DataAqc.plc.ReadFloat(Address("速度设定")), recipe.Speed, tolerance)
            && NearlyEqual(DataAqc.plc.ReadFloat(Address("拉伸位移上限")), recipe.TensileDistanceLimit, tolerance)
            && (recipe.TensileForceLimit <= 0f
                || NearlyEqual(DataAqc.plc.ReadFloat(Address("拉伸力上限")), recipe.TensileForceLimit, tolerance))
            && NearlyEqual(DataAqc.plc.ReadFloat(Address("停机比例设定")), recipe.ShutdownRatio, tolerance)
            && DataAqc.plc.ReadUShort(Address("停机延时设定")) == recipe.ShutdownDelay;
    }

    private static bool NearlyEqual(float actual, float expected, float tolerance)
    {
        return Math.Abs(actual - expected) <= tolerance;
    }

    private static bool IsPlcConnected()
    {
        return DataAqc.plc?.Client is { Connected: true }
            && bool.TryParse(DataAqc.plc.ConnectState, out bool connected)
            && connected;
    }
}
