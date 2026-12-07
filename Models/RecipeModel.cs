using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TensileNeW.Models
{
    public sealed class RecipeStageParameters
    {
        public float StrokeStampingForce { get; set; }
        public float ClosedLoopStampingForce { get; set; }
        public ushort ShutdownDelay { get; set; }
        public float ShutdownRatio { get; set; }
        public float Speed { get; set; }
        public float TensileDistanceLimit { get; set; }
        public float TensileForceLimit { get; set; }

        public static RecipeStageParameters FromRecipe(RecipeModel recipe) => new()
        {
            StrokeStampingForce = recipe.StrokeStampingForce,
            ClosedLoopStampingForce = recipe.ClosedLoopStampingForce,
            ShutdownDelay = recipe.ShutdownDelay,
            ShutdownRatio = recipe.ShutdownRatio,
            Speed = recipe.Speed,
            TensileDistanceLimit = recipe.TensileDistanceLimit,
            TensileForceLimit = recipe.TensileForceLimit
        };

        public RecipeStageParameters Clone() => new()
        {
            StrokeStampingForce = StrokeStampingForce,
            ClosedLoopStampingForce = ClosedLoopStampingForce,
            ShutdownDelay = ShutdownDelay,
            ShutdownRatio = ShutdownRatio,
            Speed = Speed,
            TensileDistanceLimit = TensileDistanceLimit,
            TensileForceLimit = TensileForceLimit
        };
    }

    /// <summary>
    /// 配方
    /// </summary>
    public class RecipeModel : ObservableObject
    { 
        public const float DefaultStrokeStampingForce = 100f;
        public const float DefaultClosedLoopStampingForce = 38f;
        public const ushort DefaultShutdownDelay = 10;
        public const float DefaultShutdownRatio = 0.8f;
        public const float DefaultSpeed = 1f;
        public const float DefaultTensileDistanceLimit = 100f;
        public const float DefaultTensileForceLimit = 200f;

        public static RecipeModel CreateDefault(string recipeName)
        {
            return new RecipeModel
            {
                RecipeName = recipeName,
                StrokeStampingForce = DefaultStrokeStampingForce,
                ClosedLoopStampingForce = DefaultClosedLoopStampingForce,
                ShutdownDelay = DefaultShutdownDelay,
                ShutdownRatio = DefaultShutdownRatio,
                Speed = DefaultSpeed,
                TensileDistanceLimit = DefaultTensileDistanceLimit,
                TensileForceLimit = DefaultTensileForceLimit
            };
        }

        public static RecipeModel CreateBuiltIn(
            string recipeName,
            float strokeStampingForce,
            float closedLoopStampingForce,
            ushort shutdownDelay,
            float shutdownRatio,
            float speed,
            float tensileDistanceLimit)
        {
            return new RecipeModel
            {
                RecipeName = recipeName,
                StrokeStampingForce = strokeStampingForce,
                ClosedLoopStampingForce = closedLoopStampingForce,
                ShutdownDelay = shutdownDelay,
                ShutdownRatio = shutdownRatio,
                Speed = speed,
                TensileDistanceLimit = tensileDistanceLimit,
                TensileForceLimit = string.Equals(recipeName, "FLC", StringComparison.Ordinal) ? 600f : DefaultTensileForceLimit,
                IsBuiltInRecipe = true
            };
        }

        public RecipeModel CloneForUser()
        {
            return new RecipeModel
            {
                RecipeName = RecipeName,
                StrokeStampingForce = StrokeStampingForce,
                ClosedLoopStampingForce = ClosedLoopStampingForce,
                ShutdownDelay = ShutdownDelay,
                ShutdownRatio = ShutdownRatio,
                Speed = Speed,
                TensileDistanceLimit = TensileDistanceLimit,
                TensileForceLimit = TensileForceLimit,
                IsTwoStageSpeed = IsTwoStageSpeed,
                TwoStageSwitchDistance = TwoStageSwitchDistance,
                SecondStageSpeed = SecondStageSpeed,
                FirstStageParameters = FirstStageParameters?.Clone(),
                SecondStageParameters = SecondStageParameters?.Clone()
            };
        }

        public RecipeStageParameters GetFirstStageParameters() =>
            FirstStageParameters?.Clone() ?? RecipeStageParameters.FromRecipe(this);

        public RecipeStageParameters GetSecondStageParameters() =>
            SecondStageParameters?.Clone() ?? RecipeStageParameters.FromRecipe(this);

        /// <summary>
        /// 内置默认配方只参与运行时列表展示，不写入用户 Setting.json。
        /// </summary>
        [JsonIgnore]
        public bool IsBuiltInRecipe { get; set; }

        private bool _isTwoStageSpeed;
        public bool IsTwoStageSpeed
        {
            get => _isTwoStageSpeed;
            set
            {
                if (SetProperty(ref _isTwoStageSpeed, value))
                {
                    OnPropertyChanged(nameof(HasValidTwoStageSpeedConfiguration));
                }
            }
        }

        private float _twoStageSwitchDistance;
        public float TwoStageSwitchDistance
        {
            get => _twoStageSwitchDistance;
            set
            {
                if (SetProperty(ref _twoStageSwitchDistance, value))
                {
                    OnPropertyChanged(nameof(HasValidTwoStageSpeedConfiguration));
                }
            }
        }

        private float _secondStageSpeed;
        public float SecondStageSpeed
        {
            get => _secondStageSpeed;
            set
            {
                if (SetProperty(ref _secondStageSpeed, value))
                {
                    OnPropertyChanged(nameof(HasValidTwoStageSpeedConfiguration));
                }
            }
        }

        [JsonIgnore]
        public bool HasValidTwoStageSpeedConfiguration =>
            IsTwoStageSpeed &&
            float.IsFinite(TwoStageSwitchDistance) &&
            TwoStageSwitchDistance > 0f &&
            float.IsFinite(SecondStageSpeed) &&
            SecondStageSpeed > 0f;

        // 旧版二段速格式仅保留源码，运行时 JSON 不再读取或写入。
        [JsonIgnore]
        public RecipeStageParameters? FirstStageParameters { get; set; }

        [JsonIgnore]
        public RecipeStageParameters? SecondStageParameters { get; set; }

        /// <summary>
        ///   冲程压边力设定
        /// </summary>
        private float _StrokeStampingForce;
        public float StrokeStampingForce
        {
            get => _StrokeStampingForce;
            set => SetProperty(ref _StrokeStampingForce, value);
        }


        /// <summary>
        ///  闭环压边力设定
        /// </summary>
        private float _ClosedLoopStampingForce;
        public float ClosedLoopStampingForce
        {
            get => _ClosedLoopStampingForce;
            set => SetProperty(ref _ClosedLoopStampingForce, value);
        }

        /// <summary>
        /// 停机延时设定
        /// </summary>
        private ushort _ShutdownDelay;
        public ushort ShutdownDelay
        {
            get => _ShutdownDelay;
            set => SetProperty(ref _ShutdownDelay, value);
        }


        /// <summary>
        /// 停机比例设定
        /// </summary>
        private float _ShutdownRatio;
        public float ShutdownRatio
        {
            get => _ShutdownRatio;
            set => SetProperty(ref _ShutdownRatio, value);
        }



        /// <summary>
        /// 速度设定
        /// </summary>
        private float _Speed;
        public float Speed
        {
            get => _Speed;
            set => SetProperty(ref _Speed, value);
        }

        /// <summary>
        /// 拉伸位移上限
        /// </summary>
        private float _TensileDistanceLimit = DefaultTensileDistanceLimit;
        public float TensileDistanceLimit
        {
            get => _TensileDistanceLimit;
            set => SetProperty(ref _TensileDistanceLimit, value);
        }

        private float _TensileForceLimit = DefaultTensileForceLimit;
        public float TensileForceLimit
        {
            get => _TensileForceLimit;
            set => SetProperty(ref _TensileForceLimit, value);
        }



        /// <summary>
        /// 配方名称
        /// </summary>
        private string _RecipeName;
        public string RecipeName
        {
            get => _RecipeName;
            set => SetProperty(ref _RecipeName, value);
        }

    }
}
