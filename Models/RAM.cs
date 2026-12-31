using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TensileNeW.Services;

namespace TensileNeW.Models
{ 
    /// <summary>
    /// 运行全局静态数据
    /// </summary>
    public static class RAM
    {
        public const string SettingFileName = "Setting.json";
        public const string DefaultRecipeFileName = "DefaultRecipe.json";
        public const int TrialDataSaveLimit = TrialPackageConfiguration.TrialDataSaveLimit;
        private const string LegacyOuterDiameterCoefficientName = "VisionRingInnerDiameterCorrectionThicknessMultiplier";
        private const string LegacyInnerDiameterCoefficientName = "VisionRingInnerDiameterThicknessScale";
        public static bool IsTrial { get; set; }
        public static int TrialStartupCount { get; private set; }
        public static int TrialDataSaveCount { get; private set; }
        public static int SaveIndex=1;
        public static bool IsVisionDetectionActive =>
            SettingModel?.VisionModuleEnabled == true && SettingModel.UseVisionDetection;
        public static Logger logger = LogManager.GetCurrentClassLogger();
        public static event Action<int> Changed;
        /// <summary>
        /// 参数设置
        /// </summary>
        public static SettingModel SettingModel { get; set; }
        public static BindingList<RecipeModel> BuiltInRecipes { get; private set; } = new();

        public static void SetTrialPackageState(TrialPackageState state)
        {
            IsTrial = state.IsTrial;
            TrialStartupCount = state.StartupCount;
            TrialDataSaveCount = state.DataSaveCount;
        }

        public static void RecordTrialStartup()
        {
            UpdateTrialCounts(incrementStartupCount: true, incrementDataSaveCount: false);
        }

        public static void RecordTrialDataAndReportSaved()
        {
            UpdateTrialCounts(incrementStartupCount: false, incrementDataSaveCount: true);
        }

        public static bool CanSaveTrialDataAndReport() =>
            !IsTrial || TrialDataSaveCount < TrialDataSaveLimit;

        private static void UpdateTrialCounts(bool incrementStartupCount, bool incrementDataSaveCount)
        {
            if (!IsTrial)
            {
                return;
            }

            try
            {
                TrialPackageState updatedState = TrialPackageConfiguration.UpdateTrialCounts(
                    AppContext.BaseDirectory,
                    new TrialPackageState(IsTrial, TrialStartupCount, TrialDataSaveCount),
                    incrementStartupCount,
                    incrementDataSaveCount);
                TrialStartupCount = updatedState.StartupCount;
                TrialDataSaveCount = updatedState.DataSaveCount;
            }
            catch (Exception ex)
            {
                logger.Warn(ex, "Failed to update trial package counters.");
            }
        }

        public static void Init()
        {
            BuiltInRecipes = LoadBuiltInRecipes();

            //读取json文件 如果不存在则创建  创建1个新的1条默认配方的json
            if (File.Exists(SettingFileName))
            {
                string settingJson = File.ReadAllText(SettingFileName);
                string upgradedSettingJson = UpgradeMissingRecipeTensileForceLimits(settingJson, false);
                if (!string.Equals(settingJson, upgradedSettingJson, StringComparison.Ordinal))
                {
                    File.WriteAllText(SettingFileName, upgradedSettingJson);
                }
                SettingModel = ReadSettingModel(upgradedSettingJson) ?? CreateDefaultSetting();

            }
            else
            {
                SettingModel = CreateDefaultSetting();
                File.WriteAllText(SettingFileName, JsonConvert.SerializeObject(SettingModel, Formatting.Indented));

            }

            EnsureValidSettings();
            TrialDataStore.InitializeRecipes(
                BuiltInRecipes,
                SettingModel.RecipeModelS ?? new System.ComponentModel.BindingList<RecipeModel>(),
                SettingModel.CurRecipeModel);
             
            logger.Info("加载配方参数");

        }

        private static SettingModel? ReadSettingModel(string json)
        {
            JToken document = JToken.Parse(json);
            if (document is JObject settings)
            {
                ReadRenamedSetting(settings, nameof(SettingModel.VisionRingOuterDiameterCorrectionCoefficientK), LegacyOuterDiameterCoefficientName);
                ReadRenamedSetting(settings, nameof(SettingModel.VisionRingInnerDiameterCorrectionCoefficientS), LegacyInnerDiameterCoefficientName);
            }

            return document.ToObject<SettingModel>();
        }

        private static void ReadRenamedSetting(JObject settings, string name, string legacyName)
        {
            JProperty? current = settings.Property(name, StringComparison.OrdinalIgnoreCase);
            if (current != null && current.Value.Type != JTokenType.Null)
                return;

            current?.Remove();
            if (settings.TryGetValue(legacyName, StringComparison.OrdinalIgnoreCase, out JToken? legacyValue) &&
                legacyValue.Type != JTokenType.Null)
            {
                settings[name] = legacyValue.DeepClone();
            }
        }

        private static string UpgradeMissingRecipeTensileForceLimits(string json, bool isBuiltInRecipeFile)
        {
            JToken root = JToken.Parse(json);
            bool upgraded = false;
            foreach (JObject recipe in EnumerateRecipeObjects(root))
            {
                JToken? limit = recipe[nameof(RecipeModel.TensileForceLimit)];
                bool isUnset = limit == null || limit.Type == JTokenType.Null ||
                    ((limit.Type == JTokenType.Float || limit.Type == JTokenType.Integer) && limit.Value<float>() <= 0f);
                if (!isUnset)
                {
                    continue;
                }

                string? recipeName = (string?)recipe[nameof(RecipeModel.RecipeName)];
                recipe[nameof(RecipeModel.TensileForceLimit)] = isBuiltInRecipeFile && string.Equals(recipeName, "FLC", StringComparison.Ordinal)
                    ? 600f
                    : RecipeModel.DefaultTensileForceLimit;
                upgraded = true;
            }

            return upgraded ? root.ToString(Formatting.Indented) : json;
        }

        private static IEnumerable<JObject> EnumerateRecipeObjects(JToken token)
        {
            if (token is JObject recipe)
            {
                if (recipe.Property(nameof(RecipeModel.RecipeName)) != null)
                {
                    yield return recipe;
                }

                foreach (JProperty property in recipe.Properties())
                {
                    foreach (JObject nestedRecipe in EnumerateRecipeObjects(property.Value))
                    {
                        yield return nestedRecipe;
                    }
                }
            }
            else if (token is JArray array)
            {
                foreach (JToken child in array.Children())
                {
                    foreach (JObject nestedRecipe in EnumerateRecipeObjects(child))
                    {
                        yield return nestedRecipe;
                    }
                }
            }
        }
        private static SettingModel CreateDefaultSetting()
        {
            var recipe = BuiltInRecipes.FirstOrDefault()?.CloneForUser() ?? RecipeModel.CreateDefault("test1");
            var setting = new SettingModel
            {
                CurRecipeModel = recipe,
                VisionCameraAutoSetParameters = SettingModel.DefaultVisionCameraAutoSetParameters
            };
            return setting;
        }

        public static void EnsureValidSettings()
        {
            if (BuiltInRecipes.Count == 0)
            {
                BuiltInRecipes = LoadBuiltInRecipes();
            }

            SettingModel ??= CreateDefaultSetting();
            SettingModel.RecipeModelS ??= new System.ComponentModel.BindingList<RecipeModel>();
            NormalizeUserRecipes();

            SettingModel.CurRecipeModel ??= BuiltInRecipes.FirstOrDefault()?.CloneForUser() ?? RecipeModel.CreateDefault("test1");
            NormalizeTwoStageRecipe(SettingModel.CurRecipeModel);

            bool currentRecipeExists = SettingModel.RecipeModelS.Any(recipe =>
                string.Equals(recipe.RecipeName, SettingModel.CurRecipeModel.RecipeName, StringComparison.Ordinal));

            if (!currentRecipeExists)
            {
                currentRecipeExists = BuiltInRecipes.Any(recipe =>
                    string.Equals(recipe.RecipeName, SettingModel.CurRecipeModel.RecipeName, StringComparison.Ordinal));
            }

            if (!currentRecipeExists)
            {
                SettingModel.CurRecipeModel = GetRuntimeRecipes().FirstOrDefault() ?? RecipeModel.CreateDefault("test1");
            }

            if (string.IsNullOrWhiteSpace(SettingModel.ColorSchemeName) ||
                !ThemeManager.Schemes.Any(scheme => string.Equals(scheme.Name, SettingModel.ColorSchemeName, StringComparison.Ordinal)))
            {
                SettingModel.ColorSchemeName = ThemeManager.DefaultSchemeName;
            }

            SettingModel.CameraDeviceId ??= string.Empty;
            SettingModel.CameraDeviceName ??= string.Empty;
            SettingModel.AnnotationName ??= string.Empty;
            SettingModel.AnnotationContent ??= string.Empty;
            SettingModel.VisionDeviceIp ??= "127.0.0.1";
            if (!double.IsFinite(SettingModel.VisionRingOuterDiameterCorrectionCoefficientK) ||
                SettingModel.VisionRingOuterDiameterCorrectionCoefficientK is < 0d or > 2d)
            {
                SettingModel.VisionRingOuterDiameterCorrectionCoefficientK = SettingModel.DefaultVisionRingOuterDiameterCorrectionCoefficientK;
            }
            if (!double.IsFinite(SettingModel.VisionRingInnerDiameterCorrectionCoefficientS) ||
                SettingModel.VisionRingInnerDiameterCorrectionCoefficientS < 0d)
            {
                SettingModel.VisionRingInnerDiameterCorrectionCoefficientS = SettingModel.DefaultVisionRingInnerDiameterCorrectionCoefficientS;
            }
            if (SettingModel.VisionDevicePort is < 1 or > 65535)
            {
                SettingModel.VisionDevicePort = 5000;
            }
            if (SettingModel.RuntimeDataSavePolicy is not SettingModel.RuntimeDataSaveAlwaysYes
                and not SettingModel.RuntimeDataSaveAskEveryTime
                and not SettingModel.RuntimeDataSaveAlwaysNo)
            {
                SettingModel.RuntimeDataSavePolicy = SettingModel.RuntimeDataSaveAlwaysNo;
            }

            if (SettingModel.RuntimeDataDeletePolicy is not SettingModel.RuntimeDataDeleteAlwaysYes
                and not SettingModel.RuntimeDataDeleteAskEveryTime
                and not SettingModel.RuntimeDataDeleteAlwaysNo)
            {
                SettingModel.RuntimeDataDeletePolicy = SettingModel.RuntimeDataDeleteAlwaysYes;
            }

            if (SettingModel.AutoSavePolicy is not SettingModel.AutoSaveAlwaysYes
                and not SettingModel.AutoSaveAskEveryTime
                and not SettingModel.AutoSaveAlwaysNo)
            {
                SettingModel.AutoSavePolicy = SettingModel.AutoSaveAskEveryTime;
            }
        }

        public static BindingList<RecipeModel> GetRuntimeRecipes()
        {
            var recipes = new BindingList<RecipeModel>();
            foreach (var recipe in BuiltInRecipes)
            {
                recipes.Add(recipe);
            }

            foreach (var recipe in SettingModel?.RecipeModelS ?? new BindingList<RecipeModel>())
            {
                recipes.Add(recipe);
            }

            return recipes;
        }

        public static void SaveSettingModel()
        {
            if (SettingModel == null)
            {
                return;
            }

            NormalizeUserRecipes();
            File.WriteAllText(SettingFileName, JsonConvert.SerializeObject(SettingModel, Formatting.Indented));
        }

        public static void SaveMeasurementCalibration(RingMeasurementCorrectionCoefficients coefficients)
        {
            string path = Path.GetFullPath(SettingFileName);
            JObject settings = File.Exists(path)
                ? JObject.Parse(File.ReadAllText(path))
                : JObject.FromObject(SettingModel);

            SetMeasurementCoefficient(settings, nameof(SettingModel.VisionRingOuterDiameterCorrectionCoefficientK),
                LegacyOuterDiameterCoefficientName, coefficients.OuterDiameterCorrectionCoefficientK);
            SetMeasurementCoefficient(settings, nameof(SettingModel.VisionRingInnerDiameterCorrectionCoefficientS),
                LegacyInnerDiameterCoefficientName, coefficients.InnerDiameterCorrectionCoefficientS);

            string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temporaryPath, settings.ToString(Formatting.Indented));
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }

            SettingModel.VisionRingOuterDiameterCorrectionCoefficientK = coefficients.OuterDiameterCorrectionCoefficientK;
            SettingModel.VisionRingInnerDiameterCorrectionCoefficientS = coefficients.InnerDiameterCorrectionCoefficientS;
        }

        private static void SetMeasurementCoefficient(JObject settings, string name, string legacyName, double value)
        {
            settings.Property(legacyName, StringComparison.OrdinalIgnoreCase)?.Remove();
            settings.Property(name, StringComparison.OrdinalIgnoreCase)?.Remove();
            settings[name] = value;
        }

        private static void NormalizeUserRecipes()
        {
            if (SettingModel?.RecipeModelS == null)
            {
                return;
            }

            foreach (RecipeModel recipe in SettingModel.RecipeModelS)
            {
                NormalizeTwoStageRecipe(recipe);
            }

            var userRecipes = SettingModel.RecipeModelS.Where(recipe => !recipe.IsBuiltInRecipe).ToList();
            if (userRecipes.Count == SettingModel.RecipeModelS.Count)
            {
                return;
            }

            SettingModel.RecipeModelS = new BindingList<RecipeModel>(userRecipes);
        }

        private static void NormalizeTwoStageRecipe(RecipeModel recipe)
        {
            if (!recipe.HasValidTwoStageSpeedConfiguration)
            {
                recipe.IsTwoStageSpeed = false;
                recipe.TwoStageSwitchDistance = 0f;
                recipe.SecondStageSpeed = 0f;
            }

            recipe.FirstStageParameters = null;
            recipe.SecondStageParameters = null;
        }

        private static BindingList<RecipeModel> LoadBuiltInRecipes()
        {
            try
            {
                if (File.Exists(DefaultRecipeFileName))
                {
                    string defaultRecipeJson = File.ReadAllText(DefaultRecipeFileName);
                    string upgradedDefaultRecipeJson = UpgradeMissingRecipeTensileForceLimits(defaultRecipeJson, true);
                    var recipes = JsonConvert.DeserializeObject<List<RecipeModel>>(upgradedDefaultRecipeJson);
                    if (!string.Equals(defaultRecipeJson, upgradedDefaultRecipeJson, StringComparison.Ordinal))
                    {
                        try
                        {
                            File.WriteAllText(DefaultRecipeFileName, upgradedDefaultRecipeJson);
                        }
                        catch (Exception ex)
                        {
                            logger.Warn(ex, "默认配方文件升级写回失败。");
                        }
                    }
                    if (recipes is { Count: > 0 })
                    {
                        foreach (var recipe in recipes)
                        {
                            recipe.IsBuiltInRecipe = true;
                        }

                        return new BindingList<RecipeModel>(recipes);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Warn(ex, "用户配方读取失败，使用内置默认配方。");
                // Fall back to code defaults.
            }

            return new BindingList<RecipeModel>(new List<RecipeModel>
            {
                RecipeModel.CreateBuiltIn("FLC", 380, 200, 5, 0.8f, 1, RecipeModel.DefaultTensileDistanceLimit),
                RecipeModel.CreateBuiltIn("深拉试验", 108, 50, 10, 0f, 1, RecipeModel.DefaultTensileDistanceLimit),
                RecipeModel.CreateBuiltIn("铝合金冲杯", 50, 100, 10, 0.95f, 1, RecipeModel.DefaultTensileDistanceLimit),
                RecipeModel.CreateBuiltIn("杯凸", 60, 60, 8, 0.8f, 1, RecipeModel.DefaultTensileDistanceLimit)
            });
        }

        public static void ChangedIndex(int i)
        { 
            Changed?.Invoke(i);
        }

    }
}

