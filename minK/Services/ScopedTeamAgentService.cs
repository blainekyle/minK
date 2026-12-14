using mink.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Services
{
    public sealed class TeamPipelineControlGate
    {
        private readonly ConcurrentQueue<string> _injectedUserNotes = new();
        private volatile bool _pauseAfterCurrentStep;
        private volatile bool _bypassThermalWaitOnce;
        private TaskCompletionSource<bool>? _resumeSignal;
        private readonly object _gateLock = new();

        public bool IsPauseQueued => _pauseAfterCurrentStep;

        public void RequestPauseBetweenTurns()
        {
            lock (_gateLock)
            {
                _pauseAfterCurrentStep = true;
                if (_resumeSignal == null || _resumeSignal.Task.IsCompleted)
                {
                    _resumeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }

        public void ResumeTurns()
        {
            TaskCompletionSource<bool>? sig;
            lock (_gateLock)
            {
                _pauseAfterCurrentStep = false;
                sig = _resumeSignal;
                _resumeSignal = null;
            }
            sig?.TrySetResult(true);
        }

        public void BypassThermalHoldOnce()
        {
            _bypassThermalWaitOnce = true;
        }

        public bool ConsumeThermalBypass()
        {
            if (_bypassThermalWaitOnce)
            {
                _bypassThermalWaitOnce = false;
                return true;
            }
            return false;
        }

        public void InjectUserNote(string note)
        {
            if (!string.IsNullOrWhiteSpace(note))
            {
                _injectedUserNotes.Enqueue(note.Trim());
            }
        }

        public List<string> DrainInjectedUserNotes()
        {
            var list = new List<string>();
            while (_injectedUserNotes.TryDequeue(out string? n))
            {
                list.Add(n);
            }
            return list;
        }

        public bool HasQueuedUserNotes => !_injectedUserNotes.IsEmpty;

        public Task WaitIfPausedAsync(CancellationToken ct)
        {
            Task? waitTask = null;
            lock (_gateLock)
            {
                if (_pauseAfterCurrentStep)
                {
                    _resumeSignal ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waitTask = _resumeSignal.Task;
                }
            }
            return waitTask != null ? waitTask.WaitAsync(ct) : Task.CompletedTask;
        }
    }

    public sealed record ScopedWorkerAssignment(
        string ChunkId,
        string RoleName,
        string Instruction);

    public sealed record ScopedWorkerReport(
        string ChunkId,
        string ChunkLabel,
        string RoleName,
        bool ModifiedChunk,
        string UpdatedChunkText,
        string Summary,
        string QuestionsOrConcerns);

    public sealed record ScopedTeamRunResult(
        bool ReachedServer,
        bool HasCodeEdits,
        string ProposedFullContent,
        string FinalSummaryMessage);

    public interface IScopedTeamUiCallbacks
    {
        void SetPipelineHeader(string header);
        string AddStep(string title, string detail, TeamStepState initialState = TeamStepState.Pending);
        void UpdateStep(string stepId, TeamStepState state, string? detail = null, string? newTitle = null);
        void SetAssistantProgress(string statusText, bool markServerOnline = true);
        void SetInterTurnGateStatus(string bannerText, bool isPaused, bool isThermalCooling);
    }

    /// <summary>
    /// Sequential, single-active-context Orchestrator + Scoped Worker Pipeline.
    /// 1. Uses DocumentStructureService (pure C#) to compute a compact structural census & byte-range chunk map.
    /// 2. Wakes Orchestrator to create a chunked To-Do plan, then hibernates Orchestrator context.
    /// 3. Runs assigned chunk workers strictly in sequence (never parallel) to cap VRAM/power,
    ///    pausing at inter-turn checkpoints for Thermal Guard hysteresis or user pause/note injection.
    /// 4. Wakes Orchestrator to review Pass 1 worker concerns + injected user questions and optionally
    ///    dispatch a targeted Pass 2 on only the chunks needing follow-up changes.
    /// </summary>
    public class ScopedTeamAgentService
    {
        private readonly OllamaClient _ollamaClient;
        private readonly DocumentStructureService _structureService;
        private readonly DiffAndPatchService _diffService;
        private readonly ThermalMonitorService _thermalMonitor;

        private static readonly Regex NotesHeaderRegex = new(
            @"(?:^|\n)\s*(?:NOTES_FOR_ORCHESTRATOR|QUESTIONS_OR_CONCERNS|CONCERNS|NOTES)\s*:\s*([\s\S]*)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public ScopedTeamAgentService(
            OllamaClient ollamaClient,
            DocumentStructureService structureService,
            DiffAndPatchService diffService,
            ThermalMonitorService thermalMonitor)
        {
            _ollamaClient = ollamaClient;
            _structureService = structureService;
            _diffService = diffService;
            _thermalMonitor = thermalMonitor;
        }

        public static bool ShouldEngageTeamPipeline(
            string configuredMode,
            bool editModeEnabled,
            OllamaModelProfile modelProfile,
            DocumentStructureMap structureMap)
        {
            if (!editModeEnabled || structureMap.Chunks.Count == 0 || structureMap.TotalChars == 0)
            {
                return false;
            }

            string mode = (configuredMode ?? "auto").Trim().ToLowerInvariant();
            if (mode == "single") return false;
            if (mode == "team") return true;

            if (structureMap.Chunks.Count < 2) return false;

            // "auto" mode:
            // - Sub-6.5B parameter models ("Chat & Snippets" tier) engage Team Mode early (> 2,600 effective chars or > 70 lines)
            //   so they never saturate attention or mangle out-of-scope sections.
            // - 7B+ models engage Team Mode on large multi-section documents (> 10,500 effective chars or > 250 lines).
            if (modelProfile.IsSmallModel)
            {
                return structureMap.EffectiveChars >= 2600 || structureMap.TotalLines >= 70;
            }

            return structureMap.EffectiveChars >= 10500 || structureMap.TotalLines >= 250;
        }

        public async Task<ScopedTeamRunResult> RunPipelineAsync(
            AppSettings settings,
            OllamaModelProfile modelProfile,
            string documentTitle,
            string documentLanguage,
            DocumentStructureMap pass1Map,
            string userPrompt,
            TeamPipelineControlGate gate,
            IScopedTeamUiCallbacks ui,
            CancellationToken ct,
            string? extraSystemContext = null)
        {
            string baseUrl = settings.Ollama.BaseUrl;
            string modelName = settings.Ollama.ModelName;
            double temp = settings.Ollama.Temperature;
            int ctxWin = settings.Ollama.ContextWindow;
            string keepAlive = settings.Ollama.KeepAlive;

            string tierBadge = modelProfile.IsSmallModel
                ? $"{modelProfile.ParameterSizeLabel} Small-Model Safe Mode"
                : $"{(modelProfile.ParameterBillions.HasValue ? modelProfile.ParameterSizeLabel : "Multi-Section")} Scoped Mode";
            ui.SetPipelineHeader($"🧩 Scoped Team Pipeline • {tierBadge} ({pass1Map.Chunks.Count} structural chunks)");

            // Step 0: Procedural C# Structural Census (already computed in <2ms, record visually)
            string censusDetail = pass1Map.HtmlCensus != null
                ? $"HTML DOM: <style>={pass1Map.HtmlCensus.StyleTotalCharCount:N0}c, <body>={pass1Map.HtmlCensus.BodyTopLevelChildCount} children ({pass1Map.HtmlCensus.BodyTotalCharCount:N0}c), essentials={pass1Map.HtmlCensus.RemainingStructuralEssentialsCharCount:N0}c"
                : $"{pass1Map.Chunks.Count} top-level {documentLanguage} chunks ({pass1Map.EffectiveChars:N0} effective chars)";
            ui.AddStep("Procedural C# Structural Census", censusDetail, TeamStepState.Completed);

            // Step 1: Orchestrator Planning Turn
            string planStepId = ui.AddStep(
                "Orchestrator: Build Scoped To-Do Plan",
                "Inspecting structural census and assigning sequential chunk workers...",
                TeamStepState.Running);
            ui.SetAssistantProgress("Orchestrator is analyzing document structure and planning scoped worker jobs...", markServerOnline: false);

            var (planSummary, needsEdits, directAnswer, pass1Jobs) = await RunOrchestratorPlanAsync(
                baseUrl, modelName, temp, ctxWin, keepAlive,
                documentTitle, documentLanguage, pass1Map, userPrompt, ui, extraSystemContext, ct).ConfigureAwait(false);

            if (!needsEdits || pass1Jobs.Count == 0)
            {
                ui.UpdateStep(planStepId, TeamStepState.Completed, "No code modifications needed — answered directly.");
                string finalReply = !string.IsNullOrWhiteSpace(directAnswer)
                    ? directAnswer
                    : (!string.IsNullOrWhiteSpace(planSummary) ? planSummary : "No document changes were required.");
                return new ScopedTeamRunResult(true, false, pass1Map.NormalizedText, finalReply);
            }

            ui.UpdateStep(
                planStepId,
                TeamStepState.Completed,
                $"{planSummary} (Queued {pass1Jobs.Count} sequential worker(s); Orchestrator context hibernated)");

            // Pre-register Pass 1 worker steps in the UI checklist so user sees remaining steps upfront
            var pass1StepIds = new List<string>(pass1Jobs.Count);
            for (int i = 0; i < pass1Jobs.Count; i++)
            {
                var job = pass1Jobs[i];
                var chunk = pass1Map.FindChunk(job.ChunkId)!;
                pass1StepIds.Add(ui.AddStep(
                    $"Worker {i + 1}/{pass1Jobs.Count}: {chunk.Label}",
                    $"Queued — {job.Instruction}",
                    TeamStepState.Pending));
            }
            string reviewStepId = ui.AddStep(
                "Orchestrator: Review Changes & Worker Questions",
                "Waiting for Pass 1 team sequence to finish...",
                TeamStepState.Pending);

            // Step 2: Execute Pass 1 Workers Sequentially (One Active Context at a Time)
            var pass1UpdatedChunks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var workerReports = new List<ScopedWorkerReport>();
            var allInjectedNotes = new List<string>();

            for (int i = 0; i < pass1Jobs.Count; i++)
            {
                var job = pass1Jobs[i];
                string stepId = pass1StepIds[i];
                var chunk = pass1Map.FindChunk(job.ChunkId)!;

                await WaitAtInterTurnCheckpointAsync(settings, gate, ui, stepId, allInjectedNotes, ct).ConfigureAwait(false);

                ui.UpdateStep(stepId, TeamStepState.Running, $"Editing lines {chunk.StartLine}-{chunk.EndLine} ({chunk.EffectiveCharCount:N0} chars)...");
                ui.SetAssistantProgress(
                    $"{planSummary}\n\n[Pass 1 — Worker {i + 1} of {pass1Jobs.Count}: `{chunk.Label}`]");

                var report = await RunScopedWorkerAsync(
                    baseUrl, modelName, temp, ctxWin, keepAlive,
                    documentTitle, documentLanguage, pass1Map, chunk, job, allInjectedNotes, ct).ConfigureAwait(false);

                workerReports.Add(report);
                if (report.ModifiedChunk)
                {
                    pass1UpdatedChunks[chunk.Id] = report.UpdatedChunkText;
                    string noteSuffix = HasMeaningfulConcern(report.QuestionsOrConcerns)
                        ? $" • Raised note: {Truncate(report.QuestionsOrConcerns, 95)}"
                        : "";
                    ui.UpdateStep(stepId, TeamStepState.Completed, $"Updated ({report.Summary}){noteSuffix}");
                }
                else
                {
                    string noteSuffix = HasMeaningfulConcern(report.QuestionsOrConcerns)
                        ? $"Note: {Truncate(report.QuestionsOrConcerns, 95)}"
                        : "No change required in this chunk.";
                    ui.UpdateStep(stepId, TeamStepState.Skipped, noteSuffix);
                }
            }

            string afterPass1Text = DocumentStructureService.ApplyChunkReplacements(pass1Map, pass1UpdatedChunks);

            // Step 3: Wake Orchestrator to Review Pass 1 + Worker Questions + Any Injected User Notes
            await WaitAtInterTurnCheckpointAsync(settings, gate, ui, reviewStepId, allInjectedNotes, ct).ConfigureAwait(false);
            allInjectedNotes.AddRange(gate.DrainInjectedUserNotes());

            ui.UpdateStep(reviewStepId, TeamStepState.Running, "Reviewing worker edits, cross-chunk concerns, and user notes...");
            ui.SetAssistantProgress($"{planSummary}\n\n[Orchestrator awake — reviewing team notes & checking if Pass 2 is needed...]");

            var pass2Map = _structureService.Analyze(afterPass1Text, documentLanguage, documentTitle);
            var (reviewSummary, secondPassJobs) = await RunOrchestratorReviewAsync(
                baseUrl, modelName, temp, ctxWin, keepAlive,
                documentTitle, documentLanguage, pass2Map, userPrompt,
                workerReports, allInjectedNotes, ct).ConfigureAwait(false);

            string finalDocumentText = afterPass1Text;

            if (secondPassJobs.Count > 0)
            {
                ui.UpdateStep(
                    reviewStepId,
                    TeamStepState.Completed,
                    $"Scheduled Pass 2 for {secondPassJobs.Count} follow-up chunk(s): {string.Join(", ", secondPassJobs.Select(j => j.ChunkId))}");

                var pass2StepIds = new List<string>(secondPassJobs.Count);
                for (int i = 0; i < secondPassJobs.Count; i++)
                {
                    var job = secondPassJobs[i];
                    var chunk = pass2Map.FindChunk(job.ChunkId)!;
                    pass2StepIds.Add(ui.AddStep(
                        $"Pass 2 Worker {i + 1}/{secondPassJobs.Count}: {chunk.Label}",
                        $"Queued — {job.Instruction}",
                        TeamStepState.Pending));
                }

                var pass2UpdatedChunks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < secondPassJobs.Count; i++)
                {
                    var job = secondPassJobs[i];
                    string stepId = pass2StepIds[i];
                    var chunk = pass2Map.FindChunk(job.ChunkId)!;

                    await WaitAtInterTurnCheckpointAsync(settings, gate, ui, stepId, allInjectedNotes, ct).ConfigureAwait(false);
                    allInjectedNotes.AddRange(gate.DrainInjectedUserNotes());

                    ui.UpdateStep(stepId, TeamStepState.Running, $"Applying follow-up edits (lines {chunk.StartLine}-{chunk.EndLine})...");
                    ui.SetAssistantProgress($"{reviewSummary}\n\n[Pass 2 — Worker {i + 1} of {secondPassJobs.Count}: `{chunk.Label}`]");

                    var report = await RunScopedWorkerAsync(
                        baseUrl, modelName, temp, ctxWin, keepAlive,
                        documentTitle, documentLanguage, pass2Map, chunk, job, allInjectedNotes, ct).ConfigureAwait(false);

                    workerReports.Add(report);
                    if (report.ModifiedChunk)
                    {
                        pass2UpdatedChunks[chunk.Id] = report.UpdatedChunkText;
                        ui.UpdateStep(stepId, TeamStepState.Completed, $"Follow-up applied ({report.Summary})");
                    }
                    else
                    {
                        ui.UpdateStep(stepId, TeamStepState.Skipped, "No additional changes needed.");
                    }
                }

                finalDocumentText = DocumentStructureService.ApplyChunkReplacements(pass2Map, pass2UpdatedChunks);

                // If user injected additional questions during Pass 2, append final note acknowledgment
                var lateNotes = gate.DrainInjectedUserNotes();
                if (lateNotes.Count > 0)
                {
                    allInjectedNotes.AddRange(lateNotes);
                }
            }
            else
            {
                ui.UpdateStep(reviewStepId, TeamStepState.Completed, "All chunks verified — no second pass required.");
            }

            ui.SetInterTurnGateStatus("", isPaused: false, isThermalCooling: false);

            bool anyCodeChanged = finalDocumentText != pass1Map.NormalizedText;
            string finalNarrative = BuildFinalTeamSummary(planSummary, reviewSummary, workerReports, anyCodeChanged);

            return new ScopedTeamRunResult(
                ReachedServer: true,
                HasCodeEdits: anyCodeChanged,
                ProposedFullContent: finalDocumentText,
                FinalSummaryMessage: finalNarrative);
        }

        private async Task WaitAtInterTurnCheckpointAsync(
            AppSettings settings,
            TeamPipelineControlGate gate,
            IScopedTeamUiCallbacks ui,
            string nextStepId,
            List<string> collectedNotes,
            CancellationToken ct)
        {
            collectedNotes.AddRange(gate.DrainInjectedUserNotes());

            // 1. User Pause Gate
            if (gate.IsPauseQueued)
            {
                ui.UpdateStep(nextStepId, TeamStepState.Paused);
                ui.SetInterTurnGateStatus(
                    "⏸ Paused between team turns — you can inject a question/note below or click Resume.",
                    isPaused: true,
                    isThermalCooling: false);
                await gate.WaitIfPausedAsync(ct).ConfigureAwait(false);
                collectedNotes.AddRange(gate.DrainInjectedUserNotes());
                ui.SetInterTurnGateStatus("", isPaused: false, isThermalCooling: false);
            }

            // 2. Thermal Guard Hysteresis Gate (Pause >= PauseCelsius, Resume <= ResumeCelsius)
            if (settings.ThermalGuardEnabled)
            {
                int pauseThresh = Math.Clamp(settings.ThermalPauseCelsius, 55, 105);
                int resumeThresh = Math.Clamp(settings.ThermalResumeCelsius, 40, pauseThresh - 3);

                var snap = _thermalMonitor.ReadCurrentSnapshot();
                if (snap.HasTemperatureSensor && snap.MaxTempCelsius.HasValue && snap.MaxTempCelsius.Value >= pauseThresh)
                {
                    ui.UpdateStep(nextStepId, TeamStepState.Cooling);
                    while (!ct.IsCancellationRequested)
                    {
                        if (gate.ConsumeThermalBypass())
                        {
                            break;
                        }

                        var current = _thermalMonitor.ReadCurrentSnapshot();
                        double? maxT = current.MaxTempCelsius;
                        if (!current.HasTemperatureSensor || !maxT.HasValue || maxT.Value <= resumeThresh)
                        {
                            break;
                        }

                        ui.SetInterTurnGateStatus(
                            $"🌡 Thermal Guard cooling ({current.SensorSource}: {maxT.Value:0.#}°C → target ≤ {resumeThresh}°C)...",
                            isPaused: false,
                            isThermalCooling: true);

                        await Task.Delay(1500, ct).ConfigureAwait(false);
                        collectedNotes.AddRange(gate.DrainInjectedUserNotes());

                        if (gate.IsPauseQueued)
                        {
                            ui.SetInterTurnGateStatus(
                                "⏸ Paused between team turns.",
                                isPaused: true,
                                isThermalCooling: false);
                            await gate.WaitIfPausedAsync(ct).ConfigureAwait(false);
                        }
                    }

                    ui.SetInterTurnGateStatus("", isPaused: false, isThermalCooling: false);
                }
            }

            // 3. Configured Inter-Turn Cooldown or Battery Breather
            int delaySec = Math.Clamp(settings.InterTurnCooldownSeconds, 0, 30);
            if (delaySec == 0 && settings.PauseBetweenTurnsOnBattery)
            {
                var pwr = _thermalMonitor.ReadCurrentSnapshot();
                if (pwr.IsOnBatteryPower)
                {
                    delaySec = 2;
                }
            }

            if (delaySec > 0)
            {
                ui.SetInterTurnGateStatus(
                    $"⏳ Inter-turn hardware breather ({delaySec}s)...",
                    isPaused: false,
                    isThermalCooling: false);
                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
                ui.SetInterTurnGateStatus("", isPaused: false, isThermalCooling: false);
            }

            collectedNotes.AddRange(gate.DrainInjectedUserNotes());
        }

        private async Task<(string PlanSummary, bool NeedsEdits, string DirectAnswer, List<ScopedWorkerAssignment> Jobs)> RunOrchestratorPlanAsync(
            string baseUrl,
            string modelName,
            double temperature,
            int contextWindow,
            string keepAlive,
            string title,
            string language,
            DocumentStructureMap map,
            string userPrompt,
            IScopedTeamUiCallbacks ui,
            string? extraSystemContext,
            CancellationToken ct)
        {
            string systemPrompt = """
You are the Lead Structural Orchestrator inside minK's Scoped Team Pipeline.
You do NOT write full code yourself. Instead, you examine the procedural structural census of the active document and break the user's request into sequential jobs assigned to specific chunk IDs.

RETURN STRICT JSON ONLY matching this exact schema:
{
  "planSummary": "1-2 sentence overview of the plan",
  "needsCodeEdits": true,
  "directAnswer": "",
  "jobs": [
    {
      "chunkId": "exact chunk ID from the Addressable Chunks list, e.g. body-1 or head-style",
      "role": "short specialist role title",
      "instruction": "precise, self-contained edit instruction for ONLY this chunk"
    }
  ]
}

RULES:
1. Assign ONLY chunk IDs that actually need changes. Do NOT assign untouched chunks.
2. Keep jobs non-overlapping and ordered logically (e.g. markup chunks first, then head-style or script chunks).
3. If the user is only asking a question and NOT requesting code modifications, set "needsCodeEdits": false, put your helpful answer in "directAnswer", and return "jobs": [].
""" + (string.IsNullOrWhiteSpace(extraSystemContext) ? "" : "\n" + extraSystemContext);

            string prompt = $$"""
{{map.CompactOutlineForOrchestrator}}

User Request:
{{userPrompt}}
""";

            int planCtx = Math.Min(contextWindow, 8192);
            string rawJson = await _ollamaClient.GenerateSingleAsync(
                baseUrl,
                modelName,
                prompt,
                systemPrompt,
                Math.Min(temperature, 0.2),
                planCtx,
                jsonFormat: true,
                keepAlive: keepAlive,
                onPartialProgress: _ => ui.SetAssistantProgress("Orchestrator is drafting the chunked execution plan..."),
                ct: ct).ConfigureAwait(false);

            string planSummary = "Scoped edit plan created.";
            bool needsEdits = true;
            string directAnswer = "";
            var jobs = new List<ScopedWorkerAssignment>();

            if (TryParseLooseJson(rawJson, out var doc) && doc != null)
            {
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("planSummary", out var ps) && ps.ValueKind == JsonValueKind.String)
                    {
                        planSummary = ps.GetString()?.Trim() ?? planSummary;
                    }
                    if (root.TryGetProperty("needsCodeEdits", out var ne) &&
                        (ne.ValueKind == JsonValueKind.True || ne.ValueKind == JsonValueKind.False))
                    {
                        needsEdits = ne.GetBoolean();
                    }
                    if (root.TryGetProperty("directAnswer", out var da) && da.ValueKind == JsonValueKind.String)
                    {
                        directAnswer = da.GetString()?.Trim() ?? "";
                    }

                    if (root.TryGetProperty("jobs", out var jobsEl) && jobsEl.ValueKind == JsonValueKind.Array)
                    {
                        var seenChunks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in jobsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            string? cid = item.TryGetProperty("chunkId", out var cProp) ? cProp.GetString() : null;
                            string? role = item.TryGetProperty("role", out var rProp) ? rProp.GetString() : null;
                            string? instr = item.TryGetProperty("instruction", out var iProp) ? iProp.GetString() : null;

                            var matched = ResolveChunkFuzzy(map, cid);
                            if (matched != null && seenChunks.Add(matched.Id) && !string.IsNullOrWhiteSpace(instr))
                            {
                                jobs.Add(new ScopedWorkerAssignment(
                                    matched.Id,
                                    string.IsNullOrWhiteSpace(role) ? $"Chunk Worker ({matched.Id})" : role.Trim(),
                                    instr.Trim()));
                                if (jobs.Count >= 6) break;
                            }
                        }
                    }
                }
            }

            // Fallback heuristic if a tiny model failed JSON schema when user asked for an edit
            if (needsEdits && jobs.Count == 0 && string.IsNullOrWhiteSpace(directAnswer))
            {
                var ranked = RankRelevantChunksFallback(map, userPrompt).Take(3).ToList();
                foreach (var c in ranked)
                {
                    jobs.Add(new ScopedWorkerAssignment(
                        c.Id,
                        $"Scoped Worker ({c.Id})",
                        $"Apply the user's request to `{c.Label}` if applicable: {userPrompt}"));
                }
            }

            return (planSummary, needsEdits, directAnswer, jobs);
        }

        private async Task<ScopedWorkerReport> RunScopedWorkerAsync(
            string baseUrl,
            string modelName,
            double temperature,
            int contextWindow,
            string keepAlive,
            string title,
            string language,
            DocumentStructureMap map,
            DocumentChunk chunk,
            ScopedWorkerAssignment job,
            List<string> userNotes,
            CancellationToken ct)
        {
            string rawSlice = map.ExtractSlice(chunk);
            var chunkVault = Base64AssetVault.VirtualizeDocument(rawSlice);
            string maskedSlice = chunkVault.StubbedText;
            string assetLegend = chunkVault.BuildSystemPromptLegend();

            string systemPrompt = $$"""
You are `{{job.RoleName}}`, a focused specialist worker in minK's Scoped Team Pipeline.
You are ONLY editing chunk `[{{chunk.Id}}] {{chunk.Label}}` (lines {{chunk.StartLine}}-{{chunk.EndLine}} of `{{title}}`).
All other parts of the file are locked and handled by other team workers.

RULES:
1. First write a 1-sentence summary of what you changed in this chunk.
2. Output your edits to THIS CHUNK ONLY using targeted SEARCH/REPLACE blocks:
<<<<<<< SEARCH
exact lines from this chunk
=======
updated lines
>>>>>>> REPLACE
(Or, if rewriting this entire chunk is cleaner, output the complete updated chunk inside a single ```{{language}} code fence — never output parts of the document outside this chunk.)
3. Preserve any `https://mink.b64/...` asset URLs verbatim unless asked to remove or move that asset.
4. At the very end of your response, add:
NOTES_FOR_ORCHESTRATOR:
- Any cross-chunk dependencies (e.g. new CSS classes or JS IDs another chunk worker should update), questions, or `None`.{{assetLegend}}
""";

            var promptSb = new StringBuilder();
            promptSb.AppendLine($"Assigned Task from Orchestrator: {job.Instruction}");
            if (userNotes.Count > 0)
            {
                promptSb.AppendLine("Additional User Steering Notes:");
                foreach (string n in userNotes)
                {
                    promptSb.AppendLine($"- {n}");
                }
            }
            promptSb.AppendLine();
            promptSb.AppendLine($"Current Chunk Content (`[{chunk.Id}] {chunk.Label}`):");
            promptSb.AppendLine($"```{language}");
            promptSb.AppendLine(maskedSlice);
            promptSb.AppendLine("```");

            string rawResponse = await _ollamaClient.GenerateSingleAsync(
                baseUrl,
                modelName,
                promptSb.ToString(),
                systemPrompt,
                temperature,
                contextWindow,
                jsonFormat: false,
                keepAlive: keepAlive,
                onPartialProgress: null,
                ct: ct).ConfigureAwait(false);

            string notes = "None";
            string bodyWithoutNotes = rawResponse;
            var notesMatch = NotesHeaderRegex.Match(rawResponse);
            if (notesMatch.Success)
            {
                notes = notesMatch.Groups[1].Value.Trim();
                bodyWithoutNotes = rawResponse[..notesMatch.Index].Trim();
            }

            bool extracted = _diffService.TryExtractProposedContent(
                maskedSlice,
                bodyWithoutNotes,
                editModeEnabled: true,
                out string proposedMasked,
                out string cleanExplanation);

            // In an isolated single-chunk sandbox, a fenced replacement of the chunk itself is safe even if shorter than 65%
            if (!extracted)
            {
                var fence = Regex.Match(bodyWithoutNotes, @"```(?:[a-zA-Z0-9_+-]*)[ \t]*\r?\n([\s\S]*?)```");
                if (fence.Success)
                {
                    string cand = DiffAndPatchService.NormalizeLineEndings(fence.Groups[1].Value);
                    if (cand.EndsWith("\n", StringComparison.Ordinal) && !maskedSlice.EndsWith("\n", StringComparison.Ordinal))
                    {
                        cand = cand[..^1];
                    }
                    if (!string.IsNullOrWhiteSpace(cand) && cand != maskedSlice &&
                        !cand.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase))
                    {
                        proposedMasked = cand;
                        extracted = true;
                        cleanExplanation = bodyWithoutNotes.Remove(fence.Index, fence.Length).Trim();
                    }
                }
            }

            if (!extracted)
            {
                return new ScopedWorkerReport(
                    chunk.Id,
                    chunk.Label,
                    job.RoleName,
                    ModifiedChunk: false,
                    UpdatedChunkText: rawSlice,
                    Summary: "No edits applied",
                    QuestionsOrConcerns: notes);
            }

            string restoredChunk = chunkVault.HasAssets
                ? chunkVault.RestoreToRealDocument(proposedMasked, language)
                : proposedMasked;
            string summaryLine = FirstLineSummary(chunkVault.PrettifyAssistantExplanation(cleanExplanation), $"Updated {chunk.Label}");

            return new ScopedWorkerReport(
                chunk.Id,
                chunk.Label,
                job.RoleName,
                ModifiedChunk: restoredChunk != rawSlice,
                UpdatedChunkText: restoredChunk,
                Summary: summaryLine,
                QuestionsOrConcerns: notes);
        }

        private async Task<(string ReviewSummary, List<ScopedWorkerAssignment> SecondPassJobs)> RunOrchestratorReviewAsync(
            string baseUrl,
            string modelName,
            double temperature,
            int contextWindow,
            string keepAlive,
            string title,
            string language,
            DocumentStructureMap updatedMap,
            string originalUserPrompt,
            List<ScopedWorkerReport> pass1Reports,
            List<string> injectedUserNotes,
            CancellationToken ct)
        {
            bool anyConcerns = pass1Reports.Any(r => HasMeaningfulConcern(r.QuestionsOrConcerns));
            bool anyUserNotes = injectedUserNotes.Count > 0;

            // Fast path: if Pass 1 succeeded cleanly with zero worker concerns and zero mid-run user notes,
            // skip an extra LLM roundtrip on straightforward edits unless multiple chunks interacted!
            if (!anyConcerns && !anyUserNotes && pass1Reports.Count <= 1 && pass1Reports.Any(r => r.ModifiedChunk))
            {
                return (pass1Reports[0].Summary, new List<ScopedWorkerAssignment>());
            }

            const string systemPrompt = """
You are the Lead Structural Orchestrator waking up after Pass 1 in minK's Scoped Team Pipeline.
Review the Pass 1 worker reports, assess any questions/concerns raised by workers, and answer any mid-run notes/questions injected by the user.
Only schedule a Pass 2 job (`secondPassJobs`) if a worker raised an actionable cross-chunk gap (for example, new classes needing `<style>` rules or new IDs needing `<script>` wiring) OR if a user's injected note requested an additional edit.

RETURN STRICT JSON ONLY matching this exact schema:
{
  "reviewSummary": "Concise cohesive summary of changes + direct answers to any user questions",
  "runSecondPass": false,
  "secondPassJobs": [
    {
      "chunkId": "exact chunk ID from Updated Chunks list",
      "role": "Follow-up Worker Role",
      "instruction": "Exact follow-up instruction for this chunk"
    }
  ]
}
""";

            var sb = new StringBuilder();
            sb.AppendLine("Updated Document Census After Pass 1:");
            sb.AppendLine(updatedMap.CompactOutlineForOrchestrator);
            sb.AppendLine();
            sb.AppendLine($"Original User Request: {originalUserPrompt}");

            if (injectedUserNotes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Mid-Run User Injected Questions / Steering Notes (MUST address in reviewSummary and/or secondPassJobs):");
                foreach (string n in injectedUserNotes)
                {
                    sb.AppendLine($"- {n}");
                }
            }

            sb.AppendLine();
            sb.AppendLine("Pass 1 Team Worker Reports:");
            foreach (var r in pass1Reports)
            {
                sb.AppendLine($"- [{r.ChunkId}] {r.ChunkLabel} ({r.RoleName}): modified={r.ModifiedChunk} | summary={r.Summary} | notes={r.QuestionsOrConcerns}");
            }

            string rawJson = await _ollamaClient.GenerateSingleAsync(
                baseUrl,
                modelName,
                sb.ToString(),
                systemPrompt,
                Math.Min(temperature, 0.2),
                Math.Min(contextWindow, 8192),
                jsonFormat: true,
                keepAlive: keepAlive,
                onPartialProgress: null,
                ct: ct).ConfigureAwait(false);

            string reviewSummary = "";
            bool runSecond = false;
            var followUps = new List<ScopedWorkerAssignment>();

            if (TryParseLooseJson(rawJson, out var doc) && doc != null)
            {
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("reviewSummary", out var rs) && rs.ValueKind == JsonValueKind.String)
                    {
                        reviewSummary = rs.GetString()?.Trim() ?? "";
                    }
                    if (root.TryGetProperty("runSecondPass", out var rsp) &&
                        (rsp.ValueKind == JsonValueKind.True || rsp.ValueKind == JsonValueKind.False))
                    {
                        runSecond = rsp.GetBoolean();
                    }

                    if (runSecond && root.TryGetProperty("secondPassJobs", out var jobsEl) && jobsEl.ValueKind == JsonValueKind.Array)
                    {
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in jobsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            string? cid = item.TryGetProperty("chunkId", out var cProp) ? cProp.GetString() : null;
                            string? role = item.TryGetProperty("role", out var rProp) ? rProp.GetString() : null;
                            string? instr = item.TryGetProperty("instruction", out var iProp) ? iProp.GetString() : null;

                            var matched = ResolveChunkFuzzy(updatedMap, cid);
                            if (matched != null && seen.Add(matched.Id) && !string.IsNullOrWhiteSpace(instr))
                            {
                                followUps.Add(new ScopedWorkerAssignment(
                                    matched.Id,
                                    string.IsNullOrWhiteSpace(role) ? $"Pass 2 Worker ({matched.Id})" : role.Trim(),
                                    instr.Trim()));
                                if (followUps.Count >= 3) break;
                            }
                        }
                    }
                }
            }

            return (reviewSummary, followUps);
        }

        private static DocumentChunk? ResolveChunkFuzzy(DocumentStructureMap map, string? requestedId)
        {
            if (string.IsNullOrWhiteSpace(requestedId)) return null;
            var exact = map.FindChunk(requestedId);
            if (exact != null) return exact;

            string needle = requestedId.Trim().Trim('[', ']');
            exact = map.FindChunk(needle);
            if (exact != null) return exact;

            return map.Chunks.FirstOrDefault(c =>
                c.Label.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                needle.Contains(c.Id, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<DocumentChunk> RankRelevantChunksFallback(DocumentStructureMap map, string userPrompt)
        {
            string lower = userPrompt.ToLowerInvariant();
            bool mentionsStyle = lower.Contains("style") || lower.Contains("color") || lower.Contains("css") ||
                                 lower.Contains("font") || lower.Contains("theme") || lower.Contains("background");

            return map.Chunks
                .OrderByDescending(c =>
                {
                    int score = 0;
                    if (mentionsStyle && c.Category == "style") score += 20;
                    foreach (string token in Regex.Split(c.Label.ToLowerInvariant(), @"[^a-z0-9]+"))
                    {
                        if (token.Length >= 3 && lower.Contains(token, StringComparison.Ordinal))
                        {
                            score += 12;
                        }
                    }
                    if (c.Category == "body-child") score += 4;
                    return score;
                });
        }

        private static bool TryParseLooseJson(string? raw, out JsonDocument? document)
        {
            document = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string trimmed = raw.Trim();
            try
            {
                document = JsonDocument.Parse(trimmed);
                return true;
            }
            catch
            {
                int firstBrace = trimmed.IndexOf('{');
                int lastBrace = trimmed.LastIndexOf('}');
                if (firstBrace >= 0 && lastBrace > firstBrace)
                {
                    try
                    {
                        document = JsonDocument.Parse(trimmed[firstBrace..(lastBrace + 1)]);
                        return true;
                    }
                    catch
                    {
                    }
                }
                return false;
            }
        }

        private static bool HasMeaningfulConcern(string? notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return false;
            string clean = notes.Trim().Trim('-', '*', '.').Trim();
            if (clean.Length < 4) return false;
            if (clean.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                clean.Equals("n/a", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("none.", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("no concerns", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("no additional", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        private static string FirstLineSummary(string? explanation, string fallback)
        {
            if (string.IsNullOrWhiteSpace(explanation)) return fallback;
            string line = explanation.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? fallback;
            return Truncate(line, 110);
        }

        private static string Truncate(string text, int maxLen)
        {
            string flat = Regex.Replace(text.Trim(), @"\s+", " ");
            return flat.Length <= maxLen ? flat : flat[..(maxLen - 1)] + "…";
        }

        private static string BuildFinalTeamSummary(
            string planSummary,
            string reviewSummary,
            List<ScopedWorkerReport> reports,
            bool anyCodeChanged)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(reviewSummary))
            {
                sb.AppendLine(reviewSummary.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(planSummary))
            {
                sb.AppendLine(planSummary.Trim());
            }

            var modified = reports.Where(r => r.ModifiedChunk).ToList();
            if (modified.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine($"Scoped edits completed across {modified.Select(m => m.ChunkId).Distinct().Count()} structural chunk(s):");
                foreach (var m in modified)
                {
                    sb.AppendLine($"• `[{m.ChunkId}]` {m.Summary}");
                }
            }
            else if (!anyCodeChanged && sb.Length == 0)
            {
                sb.Append("Reviewed relevant chunks — no document modifications were required.");
            }

            return sb.ToString().Trim();
        }
    }
}
