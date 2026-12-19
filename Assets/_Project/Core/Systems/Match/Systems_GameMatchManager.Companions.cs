using UnityEngine;

namespace PoSumo
{
    /// Presentation-companion spawning for `Systems_GameMatchManager`.
    ///
    /// Split out of the referee on 2026-08-25. The manager had reached 2294 lines
    /// holding the round state machine, scoring, the countdown, the ceremony camera
    /// beats, the HUD AND the construction of every presentation system, and both
    /// `.claude/rules/architecture.md` and `docs/project-notes.md` call out separating the
    /// referee from the presentation spawning as the wanted refactor.
    ///
    /// It is a PARTIAL of the same class rather than a new one, deliberately:
    ///
    ///  - the fourteen `enable*` flags are private fields resolved from
    ///    `GameTuning` in `Start`, with the code defaults as the fallback for a
    ///    scene that has no tuning asset. Handing them to a separate type means
    ///    either exposing all fourteen or passing a fourteen-field struct, and both
    ///    add more surface than the split removes;
    ///  - the spawn helpers parent to `transform` and read `wrestlerA`/`wrestlerB`,
    ///    so a separate type would need those too;
    ///  - and it keeps the change behaviour-preserving. Nothing here moved except
    ///    which file it sits in, so this cannot alter a match.
    ///
    /// The next step, if the referee is ever properly extracted, is to make the
    /// flags a `Systems_GameTuning`-shaped record this can take by reference — at
    /// which point this file becomes a real class with no edits to its bodies.
    public sealed partial class Systems_GameMatchManager
    {
        /// Presentation, audio and face-mood are runtime-spawned children so
        /// scenes stay manager-only and older scenes pick them up automatically.
        private void SpawnCompanionSystems()
        {
            SpawnCompanion<Systems_MatchPresentation>(enablePresentation, "Presentation");
            SpawnCompanion<Systems_MatchAudio>(enableAudio, "MatchAudio");
            // One mood driver per fighter that actually has face art.
            if (enableFaceMood && FindAnyObjectByType<Systems_FaceMood>() == null)
            {
                SpawnFaceMood(wrestlerA);
                SpawnFaceMood(wrestlerB);
            }
            if (enableBodyDamage && FindAnyObjectByType<Systems_BodyDamage>() == null)
            {
                SpawnBodyDamage(wrestlerA);
                SpawnBodyDamage(wrestlerB);
            }
            // Sweat and clay are terms in the BodyLit shader, so they ride the
            // lighting flag rather than earning a GameTuning bool of their own —
            // with the lighting rig off there is no shaded surface to wet or stain,
            // and Systems_BodySurface disables itself on the flat-shading path.
            if (enableLighting && FindAnyObjectByType<Systems_BodySurface>() == null)
            {
                SpawnBodySurface(wrestlerA);
                SpawnBodySurface(wrestlerB);
            }
            if (enableVoice && FindAnyObjectByType<Systems_FighterVoice>() == null)
            {
                SpawnVoice(wrestlerA, 1f);
                // The bracket seeds every fighter twice, so both wrestlers can be
                // the same character. Drop the second one's pitch so a Matt-vs-Matt
                // bout does not sound like one man arguing with himself.
                bool mirrorMatch = wrestlerA != null && wrestlerB != null
                                   && wrestlerA.behaviorName == wrestlerB.behaviorName;
                SpawnVoice(wrestlerB, mirrorMatch ? mirrorPitchScale : 1f);
            }
            SpawnCompanion<Systems_ImpactFx>(enableImpactFx, "ImpactFx");
            SpawnCompanion<Systems_StrikeImpulse>(enableStrikeImpulse, "StrikeImpulse");
            SpawnCompanion<Systems_KimariteCaller>(enableKimarite, "Kimarite");
            SpawnCompanion<Systems_CrowdMomentum>(enableCrowdMomentum, "CrowdMomentum");
            // Haptics and event shake. Spawned AFTER Systems_ImpactFx on purpose:
            // both subscribe to Sensor_Impact.AnyImpact, and the ordinary-collision
            // shake should be applied before the discrete-event shake stacks on top
            // of it in the same frame. Nothing depends on that ordering for
            // correctness — trauma is commutative — but it keeps the reading order
            // of the two effects the same as the order they are documented in.
            SpawnCompanion<Systems_FeelFx>(enableFeelFx, "FeelFx");
            // Rides enableAudio as well as its own flag: with the match audio off
            // the player has asked for a silent bout, and a lone scrape loop is
            // not what that means.
            SpawnCompanion<Systems_FootScrape>(enableAudio && enableFootScrape, "FootScrape");
            // Lasting scuffs and dents on the clay; replays the tournament's wear
            // onto the freshly loaded arena, like Systems_RingBlood.
            SpawnCompanion<Systems_ClayWear>(enableClayWear, "ClayWear");
            // Draws into the shared Systems_HudRoot like Systems_FightHud does,
            // so it needs no PanelSettings of its own and cannot fight the HUD
            // for draw order — that was the bug three separate UIDocuments at
            // equal sorting order caused, and one root is the fix that stuck.
            SpawnCompanion<Systems_FighterPanel>(enableFighterPanel, "FighterPanel");
            // Also after Systems_ImpactFx, and for the same reason: both watch
            // Sensor_Impact.AnyImpact independently. The shock ring has a much
            // higher speed gate (6.5 m/s against 2.2) so the two do not fire on
            // the same contacts except during a genuine slam, which is exactly
            // when both are wanted.
            SpawnCompanion<Systems_ShockwaveFx>(enableShockwave, "ShockwaveFx");
            // The directed middle tier between ImpactFx's flash and the shockwave
            // ring — same static event, tighter gate, and aimed along the blow.
            SpawnCompanion<Systems_HitSmear>(enableHitSmear, "HitSmear");
            SpawnCompanion<Systems_FighterOutline>(enableFighterOutline, "FighterOutline");
            // Held by reference: StartCountdown starts it, TickCountdown defers to
            // it. Spawned before the opening countdown in Start, so the first bout
            // gets it too.
            SpawnCompanion<Systems_TachiaiCeremony>(enableTachiaiCeremony, "TachiaiCeremony");
            _ceremony = FindAnyObjectByType<Systems_TachiaiCeremony>();
            SpawnCompanion<Systems_RingSqueezeCue>(enableRingSqueezeCue, "RingSqueezeCue");
            // ---- Spectator layer. All read-only w.r.t. the fight except the
            // mutators (game-only, like StrikeImpulse). Spawn ORDER matters
            // between the first three and the two that read them: components
            // created earlier in this same Start pass get their Start first, and
            // Caster/DirectorAI look the tension engine up with
            // FindAnyObjectByType in Start — so the engine must exist before
            // they run. FightHud itself is built by the manager's own BuildUi
            // pass and looked up, not spawned here.
            // #9/#10/#15 Consolidated & decluttered spectator layer:
            // Legacy CSV Systems_ActionLog retired in favor of zero-GC Systems_BinaryActionLogger.
            // Legacy Systems_DirectorAI retired in favor of Systems_BroadcastDirector + Systems_UtilityDirector.
            // Low-value debug overlays (BiometricsCard, JointHeatmap, FighterPanel, BiomechXRay) default OFF.
            bool developmentBuild = Debug.isDebugBuild || Application.isEditor;
            SpawnCompanion<Systems_TensionEngine>(enableTensionEngine, "TensionEngine");
            SpawnCompanion<Systems_BiometricsCard>(enableBiometrics && developmentBuild, "BiometricsCard");
            SpawnCompanion<Systems_JointHeatmap>(enableJointHeatmap && developmentBuild, "JointHeatmap");
            SpawnCompanion<Systems_Caster>(enableCaster, "Caster");
            SpawnCompanion<Systems_DirectorAI>(enableDirectorAI && !enableBroadcastDirector, "DirectorAI");
            SpawnCompanion<Systems_ArenaMutators>(enableArenaMutators, "ArenaMutators");
            // ANDed with the build type, not left to the flag alone. `enablePerfHud`
            // defaults TRUE in code and is ABSENT from GameTuning.asset, so the code
            // default is what actually runs — and Systems_PerfHud carries no guard of
            // its own. A release APK therefore shipped with the frame-time/GC overlay
            // drawn over the fight (measured on 2026-08-25).
            //
            // Same gate Systems_Telemetry uses, and for the same reason: a diagnostic
            // should be impossible to ship by forgetting a tick box. The flag still
            // works — it turns the overlay off during development — it just cannot
            // turn it ON in a release player.
            SpawnCompanion<Systems_PerfHud>(enablePerfHud && developmentBuild, "PerfHud");
            // Measurement, not presentation: ~600 distance queries a step, so the
            // same build gate as the perf HUD.
            SpawnCompanion<Systems_PhysicsAudit>(enablePhysicsAudit && developmentBuild, "PhysicsAudit");
            SpawnScreenChrome();
            // Lighting honours a scene-authored instance: drop a tuned
            // Systems_ArenaLighting into an arena scene and the runtime spawn is
            // skipped, so rig values can be composed and saved in the Editor
            // instead of only existing during Play. Absent one, spawn as usual.
            if (FindAnyObjectByType<Systems_ArenaLighting>() == null)
            {
                SpawnCompanion<Systems_ArenaLighting>(enableLighting, "ArenaLighting");
            }
            // Both AFTER the rig: lanterns hang around a built arena, and PostFx
            // reads ArenaLighting.Instance.PostProfile, which its Awake builds.
            SpawnCompanion<Systems_ArenaLanterns>(enableLighting && enableLanterns, "ArenaLanterns");
            // Optional GPU/shader passes are gated by the single RenderQualityTier preset
            // (Auto preserves each individual toggle; Low/Medium shed heavy passes cleanly).
            bool allowHeavyGpu = renderQuality == Systems_GameTuning.RenderQualityTier.Auto
                              || renderQuality == Systems_GameTuning.RenderQualityTier.High;
            bool allowMediumFx = renderQuality != Systems_GameTuning.RenderQualityTier.Low;

            // Between the rig and PostFx: it edits the profile the rig just built,
            // and PostFx reads its aberration BASELINE on wake. Disables itself on
            // mobile, so Android is untouched.
            SpawnCompanion<Systems_DesktopFx>(enableLighting && enableDesktopFx && allowMediumFx, "DesktopFx");
            SpawnCompanion<Systems_PostFx>(enableLighting && enablePostFx && allowMediumFx, "PostFx");
            SpawnCompanion<Systems_CareerRecorder>(recordCareerStats, "CareerRecorder");
            SpawnCompanion<Systems_ArenaAtmosphere>(enableAtmosphere, "Atmosphere");

            // ---- Extended Plugins & Features (items #1-#19, all brain-safe) ----
            SpawnCompanion<Systems_RadianceCascades2D>(enableLighting && enableRadianceCascades && allowHeavyGpu, "RadianceCascades2D");
            SpawnCompanion<Systems_ArenaMegaLights>(enableLighting && enableMegaLights && allowHeavyGpu, "ArenaMegaLights");
            SpawnCompanion<Systems_BroadcastDirector>(enableBroadcastDirector, "BroadcastDirector");
            if (enableSkinnedBody && FindAnyObjectByType<Systems_SkinnedBodyVisual>() == null)
            {
                SpawnSkinnedBody(wrestlerA);
                SpawnSkinnedBody(wrestlerB);
            }
            SpawnCompanion<Systems_ArenaVfx>(enableImpactFx && enableArenaVfx && allowMediumFx, "ArenaVfx");
            SpawnCompanion<Systems_GpuArenaFields>(enableClayWear && enableGpuArenaFields && allowMediumFx, "GpuArenaFields");
            if (enableSoftBody && allowHeavyGpu && FindAnyObjectByType<Systems_SoftBodyDeformer>() == null)
            {
                SpawnSoftBody(wrestlerA);
                SpawnSoftBody(wrestlerB);
            }
            SpawnCompanion<Systems_ClothSim2D>(enableClothSim && allowMediumFx, "ClothSim2D");
            SpawnCompanion<Systems_ReplayRecorder>(enableReplayRecorder, "ReplayRecorder");
            SpawnCompanion<Systems_BiomechXRay>(enableBiomechXRay && developmentBuild, "BiomechXRay");
            SpawnCompanion<Systems_GranularAudioEngine>(enableAudio && enableGranularAudio, "GranularAudioEngine");
            SpawnCompanion<Systems_BinauralHallAudio>(enableAudio && enableBinauralHall, "BinauralHallAudio");
            SpawnCompanion<Systems_InferenceBackend>(enableInferenceBackend, "InferenceBackend");
            SpawnCompanion<Systems_ProceduralVenue>(enableAtmosphere && enableProceduralVenue, "ProceduralVenue");
            SpawnCompanion<Systems_SimSpeedController>(true, "SimSpeedController");
            SpawnCompanion<Systems_MatchLifecycleHooks>(true, "MatchLifecycleHooks");
            SpawnCompanion<Systems_MatchLedgerStore>(recordCareerStats, "MatchLedgerStore");
            SpawnCompanion<Systems_VoiceSfxMatrix>(enableAudio && enableVoice, "VoiceSfxMatrix");

            // ---- UI/UX, Shader/VFX & Procedural/Animal Audio Polish (20 items, brain-safe) ----
            SpawnCompanion<Systems_ResponsiveHudPolish>(enableScreenChrome, "ResponsiveHudPolish");
            SpawnCompanion<Systems_HudDockControls>(enableScreenChrome, "HudDockControls");
            SpawnCompanion<Systems_VolumetricSmoke>(enableLighting && enableAtmosphere && allowHeavyGpu, "VolumetricSmoke");
            SpawnCompanion<Systems_AnimalVoiceSynth>(enableAudio && enableVoice, "AnimalVoiceSynth");
            SpawnCompanion<Systems_ReactiveFoleyAudio>(enableAudio && enableFootScrape, "ReactiveFoleyAudio");
            SpawnCompanion<Systems_TensionAudioRig>(enableAudio, "TensionAudioRig");
            SpawnCompanion<Systems_UiAudioCues>(enableAudio, "UiAudioCues");

            // ---- AI, Autonomy & RL Runtime Companions (consolidated, brain-safe) ----
            SpawnCompanion<Systems_PolicyDirector>(true, "PolicyDirector");
            SpawnCompanion<Systems_ObsActionGuard>(true, "ObsActionGuard");
            SpawnCompanion<Systems_UtilityDirector>(true, "UtilityDirector");
            SpawnCompanion<Systems_TacticalPlanner>(true, "TacticalPlanner");
            SpawnCompanion<Systems_KinematicsRingMemory>(true, "KinematicsRingMemory");
            SpawnCompanion<Systems_BinaryActionLogger>(enableActionLog && developmentBuild, "BinaryActionLogger");
        }

        /// The five fixed screen corners, and the agent telemetry panel behind the
        /// one of them that is a debug button.
        ///
        /// Not a plain SpawnCompanion because both need the HUD's Overlay layer
        /// handed to them and they have to be wired to each other — the chrome owns
        /// the DBG button, the panel owns what it opens, and the button tints itself
        /// from the panel's state. Safe here because BuildUi() runs before
        /// SpawnCompanionSystems() in Start, so _hud is already built.
        ///
        /// The panel is deliberately NOT gated on a development build the way
        /// Systems_PerfHud is. That gate exists because a frame-time and GC overlay
        /// drawn over the fight is a development aid that must be impossible to ship
        /// by forgetting a tick box. This panel answers a different question — which
        /// brain is driving each fighter and how it is holding up — which is worth
        /// having on the phone, is behind a button that starts closed, and costs a
        /// display:none element plus a 2 Hz array write while it is shut.
        private void SpawnScreenChrome()
        {
            if (_hud == null || _hud.Overlay == null)
            {
                return;
            }
            if (!enableScreenChrome)
            {
                return;
            }
            if (FindAnyObjectByType<Systems_ScreenChrome>() != null)
            {
                return;
            }

            Systems_AgentDebug debug = null;
            if (enableAgentDebug && FindAnyObjectByType<Systems_AgentDebug>() == null)
            {
                debug = Systems_AgentDebug.Attach(transform, _hud.Overlay, this);
            }

            // Chrome gets its OWN named layer as a CHILD of Overlay (the debug
            // panel stays on Overlay): the corner contract asserts the
            // ScreenChromeLayer holds EXACTLY the five corners, and the first
            // live harness run measured the shared panel as a sixth child.
            // Fully-qualified because this partial's usings are UnityEngine only.
            var chromeLayer = new UnityEngine.UIElements.VisualElement();
            chromeLayer.style.position = UnityEngine.UIElements.Position.Absolute;
            chromeLayer.style.left = 0;
            chromeLayer.style.top = 0;
            chromeLayer.style.right = 0;
            chromeLayer.style.bottom = 0;
            chromeLayer.pickingMode = UnityEngine.UIElements.PickingMode.Ignore;
            _hud.Overlay.Add(chromeLayer);

            Systems_ScreenChrome chrome = Systems_ScreenChrome.Attach(
                transform, chromeLayer, TogglePause,
                debug != null ? (System.Action)debug.Toggle : null,
                AppendFighterTelemetry);

            // The Dock becomes the bottom sheet that carries the chrome's bottom
            // corners and the MENU > TACHIAI > FIGHT > RESULT strip. Same flag as
            // the chrome, because it exists to frame it.
            Systems_HudSheet.Attach(transform, _hud, this);
            _settings.AddDisplayInfo("BUILD", "v" + Application.version + "  ·  " + Systems_BuildStamp.Date);

            _agentDebug = debug;
            if (debug != null)
            {
                debug.BindChrome(chrome);

                // The settings sheet is the single SYSTEM view (idea #9): resume,
                // sound, display, the fighter-debug panel, quit and the rules —
                // settings, help and diagnostics behind one door instead of
                // separate screens. Added here rather than in BuildPauseUi because
                // the panel does not exist until this spawn pass runs.
                _settings.AddDisplayAction("FIGHTER DEBUG (F3 KEY)", "OPEN", debug.Toggle);
            }

            // The engine overlay exists only in the Editor and development builds
            // (see the gate in SpawnCompanionSystems), so the row is offered only
            // when there is one — a control that silently does nothing on a
            // release phone is worse than an absent one. Spawned earlier in this
            // same pass, so the lookup finds it though its Start has not run yet.
            Systems_PerfHud perf = FindAnyObjectByType<Systems_PerfHud>();
            if (perf != null)
            {
                _settings.AddDisplayAction("ENGINE OVERLAY", "SHOW", perf.Toggle);
            }

            // Keep the scorebug out from under the frame-rate readout and the dock's
            // live strip out from under the DBG chip and the build stamp. The chrome
            // band is one touch target tall at each end, plus its own inset.
            _hud.ReserveChrome(Systems_UiKit.TOUCH_MIN + Systems_UiKit.SPACE_2,
                               Systems_UiKit.TOUCH_MIN + Systems_UiKit.SPACE_2);
        }

        /// The bottom-left telemetry stream in the arena: per fighter, name,
        /// stamina and metres of mat behind him on the LIVE rim, e.g.
        /// "MATT 82% 1.4m · JOSH 64% 0.9m". Called once a second by the chrome
        /// into its reused builder.
        private void AppendFighterTelemetry(System.Text.StringBuilder sb)
        {
            AppendFighter(sb, wrestlerA);
            if (wrestlerA != null && wrestlerB != null)
            {
                sb.Append("  ·  ");
            }
            AppendFighter(sb, wrestlerB);
            int nan = (wrestlerA != null ? wrestlerA.NanInfCount : 0) + (wrestlerB != null ? wrestlerB.NanInfCount : 0);
            sb.Append("  ·  ").Append(Mode).Append('/').Append(Systems_CameraFollow.Mode).Append(" n").Append(nan);
        }

        private void AppendFighter(System.Text.StringBuilder sb, Agent_Biped fighter)
        {
            if (fighter == null)
            {
                return;
            }
            string name = string.IsNullOrEmpty(fighter.displayNameOverride)
                ? fighter.behaviorName
                : fighter.displayNameOverride;
            sb.Append(name.ToUpperInvariant());

            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body != null)
            {
                sb.Append(' ').Append(Mathf.RoundToInt(body.Stamina * 100f)).Append('%');
            }

            // Mat left between the fighter and the nearer rim — the quantity
            // the ring-out is decided on.
            float fromCentre = Mathf.Abs(fighter.TorsoX - fighter.arenaCenterX);
            float matLeft = Mathf.Max(0f, CurrentRingHalfWidth - fromCentre);
            // Tenths by integer arithmetic: float.ToString would allocate a
            // string per fighter per second for no reason.
            int tenths = Mathf.RoundToInt(matLeft * 10f);
            sb.Append(' ').Append(tenths / 10).Append('.').Append(tenths % 10).Append('m');
        }

        /// Spawns one companion as a child of the manager, if its GameTuning flag is
        /// on and the scene does not already have one. The per-fighter companions
        /// (face mood, voice, body damage) keep their own helpers because they need
        /// arguments; everything else is this one shape, and was six copies of it.
        private void SpawnCompanion<T>(bool enabled, string objectName) where T : Component
        {
            if (!enabled || FindAnyObjectByType<T>() != null) return;
            var go = new GameObject(objectName);
            go.transform.SetParent(transform, false);
            go.AddComponent<T>();
        }

        private void SpawnBodyDamage(Agent_Biped fighter)
        {
            if (fighter == null) return;
            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null) return;
            var go = new GameObject($"Damage_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            go.AddComponent<Systems_BodyDamage>().body = body;
        }

        /// One sweat/clay driver per fighter. Bound to the body instance rather
        /// than the behaviour name because a mirror bout has two wrestlers with the
        /// same name and each needs its own material written.
        private void SpawnBodySurface(Agent_Biped fighter)
        {
            if (fighter == null) return;
            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null) return;
            var go = new GameObject($"Surface_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            go.AddComponent<Systems_BodySurface>().body = body;
        }

        /// One voice per fighter. Systems_FighterVoice disables itself when that
        /// fighter has no recorded clips in Resources, so this is safe to call for
        /// everyone — today only Matt has a voice.
        private void SpawnVoice(Agent_Biped fighter, float pitchScale)
        {
            if (fighter == null) return;
            var go = new GameObject($"Voice_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            var voice = go.AddComponent<Systems_FighterVoice>();
            // The instance, not just the name: in a mirror bout the name matches
            // both wrestlers and every voice bound to wrestlerA.
            voice.fighter = fighter;
            voice.fighterBehaviorName = fighter.behaviorName;
            voice.pitchScale = pitchScale;
        }

        private void SpawnFaceMood(Agent_Biped fighter)
        {
            if (fighter == null) return;
            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null || body.character == null || body.character.headSprite == null) return;
            var go = new GameObject($"FaceMood_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            var mood = go.AddComponent<Systems_FaceMood>();
            // See SpawnVoice: the instance disambiguates a mirror bout.
            mood.fighter = fighter;
            mood.fighterBehaviorName = fighter.behaviorName;
        }

        private void SpawnSkinnedBody(Agent_Biped fighter)
        {
            if (fighter == null) return;
            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null) return;
            var go = new GameObject($"SkinnedBody_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            go.AddComponent<Systems_SkinnedBodyVisual>().body = body;
        }

        private void SpawnSoftBody(Agent_Biped fighter)
        {
            if (fighter == null) return;
            var body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null) return;
            var go = new GameObject($"SoftBody_{fighter.behaviorName}");
            go.transform.SetParent(transform, false);
            go.AddComponent<Systems_SoftBodyDeformer>().body = body;
        }

    }
}
