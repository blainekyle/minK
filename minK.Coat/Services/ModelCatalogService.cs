using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;

namespace mink.Coat.Services
{
    public enum HardwareFitLevel
    {
        OptimalMatch,
        CompatibleSmooth,
        CpuOrSharedModerate,
        HeavyOffloadSlow,
        InsufficientResources
    }

    public sealed class CoderModelSpec
    {
        public string Tag { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string PublisherAndLicense { get; init; } = "";
        public double ParameterBillions { get; init; }
        public double DownloadSizeGb { get; init; }
        public double BaseRuntimeMemoryGb { get; init; }
        public double KvCachePer8kGb { get; init; }
        public string CapabilityTierBadge { get; init; } = "";
        public string PowerProfileNote { get; init; } = "";
        public string QualitativeAbilityNote { get; init; } = "";
        public bool IsMoe { get; init; }
    }

    public sealed class EvaluatedModelOption : ObservableObject
    {
        private bool _isInstalledLocally;

        public CoderModelSpec Spec { get; init; } = new();
        public HardwareFitLevel FitLevel { get; init; }
        public bool IsTopRecommendation { get; init; }
        public string CompatibilityBadge { get; init; } = "";
        public string DeviceFitExplanation { get; init; } = "";
        public string EstimatedSpeedNote { get; init; } = "";
        public int RecommendedContextWindow { get; init; } = 8192;
        public string RecommendedMinkMode { get; init; } = "auto";
        public int SortPriority { get; init; }

        public bool IsInstalledLocally
        {
            get => _isInstalledLocally;
            set
            {
                if (SetProperty(ref _isInstalledLocally, value))
                {
                    OnPropertyChanged(nameof(InstalledPillText));
                }
            }
        }

        public string InstalledPillText => _isInstalledLocally ? "✓ Pulled Locally" : $"{Spec.DownloadSizeGb:F1} GB download";

        public IBrush BadgeBackground => FitLevel switch
        {
            HardwareFitLevel.OptimalMatch => SolidColorBrush.Parse("#143D29"),
            HardwareFitLevel.CompatibleSmooth => SolidColorBrush.Parse("#17324D"),
            HardwareFitLevel.CpuOrSharedModerate => SolidColorBrush.Parse("#362B14"),
            HardwareFitLevel.HeavyOffloadSlow => SolidColorBrush.Parse("#3D2016"),
            _ => SolidColorBrush.Parse("#3A1A1E")
        };

        public IBrush BadgeForeground => FitLevel switch
        {
            HardwareFitLevel.OptimalMatch => SolidColorBrush.Parse("#4ADE80"),
            HardwareFitLevel.CompatibleSmooth => SolidColorBrush.Parse("#7DD3FC"),
            HardwareFitLevel.CpuOrSharedModerate => SolidColorBrush.Parse("#FCD34D"),
            HardwareFitLevel.HeavyOffloadSlow => SolidColorBrush.Parse("#FDBA74"),
            _ => SolidColorBrush.Parse("#FCA5A5")
        };
    }

    /// <summary>
    /// Curated open-weights coder catalog from verified public repositories, dynamically evaluated
    /// against the host's GPU VRAM, unified RAM, CPU cores, power source, and free disk space.
    /// </summary>
    public static class ModelCatalogService
    {
        private static readonly List<CoderModelSpec> TrustedCoderSpecs = new()
        {
            new CoderModelSpec
            {
                Tag = "qwen2.5-coder:1.5b",
                DisplayName = "Qwen 2.5 Coder — 1.5B (Q4_K_M)",
                PublisherAndLicense = "Alibaba Qwen Team • Apache-2.0 • Official Ollama Registry",
                ParameterBillions = 1.5,
                DownloadSizeGb = 1.0,
                BaseRuntimeMemoryGb = 1.6,
                KvCachePer8kGb = 0.35,
                CapabilityTierBadge = "Chat & Snippets Tier • Auto-Teams in minK",
                PowerProfileNote = "Ultra-Low (~10–22W short bursts). Runs cool and quiet on laptop batteries and Ultrabooks.",
                QualitativeAbilityNote = "Great for quick syntax Q&A, regexes, shell commands, and small functions. Automatically engages minK's Scoped Team Pipeline on larger files so it edits one DOM/code chunk at a time without mangling surrounding code."
            },
            new CoderModelSpec
            {
                Tag = "qwen2.5-coder:3b",
                DisplayName = "Qwen 2.5 Coder — 3B (Q4_K_M)",
                PublisherAndLicense = "Alibaba Qwen Team • Qwen Research / Open Weights • Official Ollama Registry",
                ParameterBillions = 3.0,
                DownloadSizeGb = 1.9,
                BaseRuntimeMemoryGb = 2.7,
                KvCachePer8kGb = 0.55,
                CapabilityTierBadge = "Chat & Snippets+ Tier • Auto-Teams in minK",
                PowerProfileNote = "Low (~18–40W). Excellent balance for thin-and-light laptops, 4 GB–6 GB GPUs, and iGPUs.",
                QualitativeAbilityNote = "Noticeably stronger logic and HTML/CSS/Python accuracy than 1.5B while staying lightweight. Pairs automatically with minK's Scoped Team Pipeline for multi-section file edits."
            },
            new CoderModelSpec
            {
                Tag = "qwen2.5-coder:7b",
                DisplayName = "Qwen 2.5 Coder — 7B (Q4_K_M)",
                PublisherAndLicense = "Alibaba Qwen Team • Apache-2.0 • Official Ollama Registry",
                ParameterBillions = 7.0,
                DownloadSizeGb = 4.7,
                BaseRuntimeMemoryGb = 5.4,
                KvCachePer8kGb = 0.95,
                CapabilityTierBadge = "Full Workbench Sweet Spot",
                PowerProfileNote = "Moderate (~50–115W during active dGPU generation; drops to 0W after 5m idle VRAM unload).",
                QualitativeAbilityNote = "Best all-around open coder model for 8 GB+ GPUs and 16 GB+ unified APUs. Reliable single-pass SEARCH/REPLACE edits, strong multi-language debugging, and sharp Orchestrator planning on large files."
            },
            new CoderModelSpec
            {
                Tag = "deepseek-coder-v2:16b",
                DisplayName = "DeepSeek Coder V2 Lite — 16B MoE (2.4B Active)",
                PublisherAndLicense = "DeepSeek AI • MIT Code / DeepSeek Open License • Official Ollama Registry",
                ParameterBillions = 16.0,
                DownloadSizeGb = 8.9,
                BaseRuntimeMemoryGb = 10.1,
                KvCachePer8kGb = 1.2,
                IsMoe = true,
                CapabilityTierBadge = "High-Speed MoE Workbench Tier",
                PowerProfileNote = "Moderate-High (~70–135W). Mixture-of-Experts activates only 2.4B params per token, saving compute & watts vs dense 14B.",
                QualitativeAbilityNote = "Delivers 7B-like token speed with deep 16B polyglot library knowledge across Rust, C++, TypeScript, Python, Go, and SQL. Requires 12 GB+ VRAM or 24 GB+ fast unified RAM."
            },
            new CoderModelSpec
            {
                Tag = "qwen2.5-coder:14b",
                DisplayName = "Qwen 2.5 Coder — 14B (Q4_K_M)",
                PublisherAndLicense = "Alibaba Qwen Team • Apache-2.0 • Official Ollama Registry",
                ParameterBillions = 14.0,
                DownloadSizeGb = 9.0,
                BaseRuntimeMemoryGb = 10.3,
                KvCachePer8kGb = 1.4,
                CapabilityTierBadge = "Pro Workbench Tier",
                PowerProfileNote = "High (~115–195W active dGPU load). Desktop AC or plugged-in workstation laptop recommended.",
                QualitativeAbilityNote = "Dense 14B architecture excels at complex multi-step UI/JS/CSS coordination, subtle edge-case bug hunting, and nuanced architectural refactors."
            },
            new CoderModelSpec
            {
                Tag = "qwen2.5-coder:32b",
                DisplayName = "Qwen 2.5 Coder — 32B (Q4_K_M)",
                PublisherAndLicense = "Alibaba Qwen Team • Apache-2.0 • Official Ollama Registry",
                ParameterBillions = 32.0,
                DownloadSizeGb = 19.8,
                BaseRuntimeMemoryGb = 21.0,
                KvCachePer8kGb = 2.4,
                CapabilityTierBadge = "Workstation Flagship Tier",
                PowerProfileNote = "Heavy (~180–320W sustained GPU load). Enable minK's Thermal Guard on compact desktops/workstations.",
                QualitativeAbilityNote = "Frontier-class open coding reasoning, full-system synthesis, and intricate refactoring—running 100% locally on 24 GB+ VRAM workstations."
            }
        };

        public static List<EvaluatedModelOption> EvaluateForHardware(
            HardwareProfile hw,
            ISet<string>? locallyInstalledModels = null)
        {
            // Determine sweet-spot target parameter size for this machine
            double targetIdealMemory = hw.ComputeKind switch
            {
                ComputeTierKind.DiscreteGpu => hw.EffectiveAcceleratorBudgetGb * 0.82,
                ComputeTierKind.UnifiedApuOrIntegratedGpu => Math.Min(hw.EffectiveAcceleratorBudgetGb * 0.65, 8.5),
                _ => Math.Min(hw.EffectiveAcceleratorBudgetGb * 0.5, 4.5)
            };

            var rawEvaluated = new List<(CoderModelSpec Spec, HardwareFitLevel Fit, int CtxWin, string FitText, string SpeedText, double Score)>();

            foreach (var spec in TrustedCoderSpecs)
            {
                double minReqMem = spec.BaseRuntimeMemoryGb + spec.KvCachePer8kGb * 0.5; // 4K ctx floor
                double req8k = spec.BaseRuntimeMemoryGb + spec.KvCachePer8kGb;
                double req16k = spec.BaseRuntimeMemoryGb + spec.KvCachePer8kGb * 2.0;
                double req32k = spec.BaseRuntimeMemoryGb + spec.KvCachePer8kGb * 4.0;

                bool enoughDisk = hw.FreeDiskGb >= spec.DownloadSizeGb + 1.5;
                bool enoughTotalSystem = hw.TotalSystemRamGb >= spec.BaseRuntimeMemoryGb + 2.0;

                if (!enoughDisk || (!enoughTotalSystem && hw.ComputeKind != ComputeTierKind.DiscreteGpu) ||
                    (hw.ComputeKind == ComputeTierKind.DiscreteGpu && minReqMem > hw.PrimaryGpu!.DedicatedVramGb + hw.TotalSystemRamGb * 0.6))
                {
                    string reason = !enoughDisk
                        ? $"Requires {spec.DownloadSizeGb:F1} GB disk space ({hw.FreeDiskGb:F1} GB free on {hw.TargetDriveRoot})."
                        : $"Requires ~{req8k:F1} GB runtime memory (device has {hw.TotalSystemRamGb:F1} GB RAM).";
                    rawEvaluated.Add((spec, HardwareFitLevel.InsufficientResources, 4096, reason, "Not recommended on this hardware.", -1000));
                    continue;
                }

                if (hw.ComputeKind == ComputeTierKind.DiscreteGpu)
                {
                    double budget = hw.EffectiveAcceleratorBudgetGb;
                    if (req8k <= budget)
                    {
                        int ctx = req32k <= budget ? 32768 : (req16k <= budget ? 16384 : 8192);
                        string fit = $"100% GPU VRAM resident ({req8k:F1} GB of {hw.PrimaryGpu!.DedicatedVramGb:F1} GB VRAM) → auto-tuned to {ctx:N0}-token context.";
                        string speed = EstimateDiscreteGpuSpeed(spec);
                        double score = 100 - Math.Abs(targetIdealMemory - req8k) * 5.5 + (spec.ParameterBillions >= 7 ? 8 : 0);
                        if (hw.IsOnBatteryPower && spec.ParameterBillions > 8) score -= 12;
                        rawEvaluated.Add((spec, HardwareFitLevel.CompatibleSmooth, ctx, fit, speed, score));
                    }
                    else if (minReqMem <= budget + 0.4)
                    {
                        string fit = $"Tight VRAM fit on {hw.PrimaryGpu!.DedicatedVramGb:F1} GB GPU — uses 4,096-token context to avoid PCIe RAM spill.";
                        string speed = EstimateDiscreteGpuSpeed(spec) + " (at 4K context)";
                        rawEvaluated.Add((spec, HardwareFitLevel.CompatibleSmooth, 4096, fit, speed, 58));
                    }
                    else
                    {
                        string fit = $"Exceeds {hw.PrimaryGpu!.DedicatedVramGb:F1} GB VRAM (needs ~{req8k:F1} GB) — partial layers will offload to system RAM over PCIe.";
                        string speed = "Slow (~4–11 tok/s due to PCIe CPU/RAM split offload).";
                        rawEvaluated.Add((spec, HardwareFitLevel.HeavyOffloadSlow, 4096, fit, speed, 15 - (req8k - budget)));
                    }
                }
                else
                {
                    double budget = hw.EffectiveAcceleratorBudgetGb;
                    if (req8k <= budget)
                    {
                        int ctx = (req16k <= budget && spec.ParameterBillions <= 7) ? 16384 : 8192;
                        string modeName = hw.ComputeKind == ComputeTierKind.UnifiedApuOrIntegratedGpu ? "unified APU/system memory" : "system RAM";
                        string fit = $"Fits in {modeName} (~{req8k:F1} GB of {hw.TotalSystemRamGb:F1} GB total RAM) with {ctx:N0}-token context.";
                        string speed = EstimateApuOrCpuSpeed(spec, hw);
                        double score = 85 - Math.Abs(targetIdealMemory - req8k) * 7.0;
                        rawEvaluated.Add((spec, HardwareFitLevel.CpuOrSharedModerate, ctx, fit, speed, score));
                    }
                    else
                    {
                        string fit = $"Heavy memory footprint (~{req8k:F1} GB of {hw.TotalSystemRamGb:F1} GB RAM) — may cause OS paging.";
                        string speed = "Very Slow (~2–6 tok/s on CPU/RAM).";
                        rawEvaluated.Add((spec, HardwareFitLevel.HeavyOffloadSlow, 4096, fit, speed, 5));
                    }
                }
            }

            double bestScore = rawEvaluated.Max(x => x.Score);
            var finalOptions = new List<EvaluatedModelOption>();

            foreach (var item in rawEvaluated.OrderByDescending(x => x.Score))
            {
                bool isBest = item.Score > 30 && Math.Abs(item.Score - bestScore) < 0.001;
                var fitLevel = isBest ? HardwareFitLevel.OptimalMatch : item.Fit;
                string badge = fitLevel switch
                {
                    HardwareFitLevel.OptimalMatch => "★ Best Match for Your Hardware",
                    HardwareFitLevel.CompatibleSmooth => "✓ Full GPU Acceleration",
                    HardwareFitLevel.CpuOrSharedModerate => "⚡ Compatible (APU / CPU Memory)",
                    HardwareFitLevel.HeavyOffloadSlow => "⚠ Exceeds VRAM (Slow RAM Offload)",
                    _ => "✕ Insufficient Memory / Disk"
                };

                bool installed = locallyInstalledModels != null &&
                                 locallyInstalledModels.Any(m =>
                                     string.Equals(m, item.Spec.Tag, StringComparison.OrdinalIgnoreCase) ||
                                     m.StartsWith(item.Spec.Tag + "-", StringComparison.OrdinalIgnoreCase));

                finalOptions.Add(new EvaluatedModelOption
                {
                    Spec = item.Spec,
                    FitLevel = fitLevel,
                    IsTopRecommendation = isBest,
                    CompatibilityBadge = badge,
                    DeviceFitExplanation = item.FitText,
                    EstimatedSpeedNote = item.SpeedText,
                    RecommendedContextWindow = item.CtxWin,
                    RecommendedMinkMode = item.Spec.ParameterBillions < 6.5 ? "auto" : "auto",
                    SortPriority = (int)Math.Round(item.Score * 10),
                    IsInstalledLocally = installed
                });
            }

            return finalOptions;
        }

        private static string EstimateDiscreteGpuSpeed(CoderModelSpec spec)
        {
            if (spec.IsMoe) return "Very Fast (~55–95 tok/s on dGPU thanks to 2.4B active MoE routing)";
            return spec.ParameterBillions switch
            {
                <= 2.0 => "Blazing (~95–160 tok/s on dGPU)",
                <= 4.0 => "Very Fast (~70–125 tok/s on dGPU)",
                <= 8.0 => "Fast (~42–85 tok/s on dGPU)",
                <= 16.0 => "Solid (~26–52 tok/s on dGPU)",
                _ => "Measured (~16–34 tok/s on 24GB+ dGPU)"
            };
        }

        private static string EstimateApuOrCpuSpeed(CoderModelSpec spec, HardwareProfile hw)
        {
            string isaNote = hw.HasAvx2 ? "AVX2" : "baseline x64";
            if (spec.IsMoe) return $"Brisk for 16B (~14–28 tok/s on {isaNote} / unified memory)";
            return spec.ParameterBillions switch
            {
                <= 2.0 => $"Snappy (~25–48 tok/s on {hw.LogicalCores}-thread {isaNote})",
                <= 4.0 => $"Responsive (~15–28 tok/s on {hw.LogicalCores}-thread {isaNote})",
                <= 8.0 => $"Moderate (~8–17 tok/s on {hw.LogicalCores}-thread {isaNote})",
                _ => $"Deliberate (~4–9 tok/s on {isaNote} RAM bandwidth)"
            };
        }
    }
}
