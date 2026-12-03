using System;
using UnityEngine;

namespace Pomapy
{
    [Serializable]
    internal sealed partial class BattleEffects
    {
        [SerializeField] GameObject windup, hit, miss, knockout;
        [SerializeField] GameObject[] slashes;
        [SerializeField] GameObject waterSplash;
        [SerializeField] Material particleMaterial;
        readonly Bursts[] sides = { new Bursts(), new Bursts() };
        string matchId;

        sealed class Bursts
        {
            public readonly Burst charge = new Burst(), contact = new Burst(), whiff = new Burst(), fall = new Burst();
            public readonly Burst[] blade = { new Burst(), new Burst(), new Burst(), new Burst() };
            public readonly JobEffects job = new JobEffects();
            public readonly Burst splash = new Burst(), embers = new Burst();
        }

        public void Show(MatchState state, float finishTicks, Transform parent)
        {
            if (matchId != state.matchId)
            {
                Clear();
                matchId = state.matchId;
            }
            if (state.phase == Phase.AnimalSelection || state.phase == Phase.InitialInput) return;
            float now = state.combatTick + finishTicks;
            for (int p = 0; p < sides.Length; p++)
            {
                var seat = state.seats[p];
                var fx = sides[p];
                var aim = new Vector3(seat.aimX, 0, seat.aimZ);
                var facing = aim.sqrMagnitude > 0 ? Quaternion.LookRotation(aim) : Quaternion.identity;
                var origin = new Vector3(seat.strikeX, 0, seat.strikeZ);
                var impact = new Vector3(seat.impactX, .46f, seat.impactZ);
                uint seed = (uint)(17 + p * 101);
                fx.charge.Sample(windup, particleMaterial, parent, seat.windupUntil - MatchController.WindupTicks,
                    now, MatchController.WindupTicks, origin + Vector3.up * .12f, facing, .09f, seed);
                fx.contact.Sample(hit, particleMaterial, parent, seat.lastImpactTick, now, 26,
                    impact, Quaternion.Euler(-65, 0, 0), seat.aimedImpact ? .21f : .14f, seed);
                fx.whiff.Sample(miss, particleMaterial, parent, seat.lastMiss, now, 18,
                    origin + aim * .98f + Vector3.up * .12f, facing, .045f, seed);
                int fallTick = state.phase == Phase.Finished && seat.hp == 0 && seat.lastImpactTick >= 0
                    ? seat.lastImpactTick + 7 : -1;
                fx.fall.Sample(knockout, particleMaterial, parent, fallTick, now, 45,
                    impact - Vector3.up * .24f, Quaternion.identity, .085f, seed);

                ShowJob(fx.job, seat, parent, state.combatTick, finishTicks, state.phase == Phase.Finished, seed);
                int strikeTick = seat.lastMeleeTick;
                var style = !SkillBuilds.Active(seat.skill) && seat.lastSkillTick == strikeTick ? seat.skill : SkillBuild.Basic;
                var point = new Vector3(seat.meleeTargetX, .45f, seat.meleeTargetZ);
                // Namu's child impact is about seven local units down the prefab's -Z axis.
                var bladeFacing = facing * Quaternion.Euler(0, 180, 0);
                for (int i = 0; i < slashes.Length; i++)
                    fx.blade[i].Sample(slashes[i], particleMaterial, parent, i == (int)style ? strikeTick : -1,
                        now, 28, point - aim * .98f, bladeFacing, .14f, seed, useAuthoredMaterials: true);
                fx.splash.Sample(waterSplash, particleMaterial, parent, style == SkillBuild.Tide ? strikeTick : -1,
                    now, 25, origin + Vector3.up * .15f, Quaternion.identity, .065f, seed);
                fx.embers.Sample(knockout, particleMaterial, parent, style == SkillBuild.Flame ? strikeTick : -1,
                    now, 18, point, Quaternion.identity, .036f, seed);
            }
        }

        public void Clear()
        {
            if (matchId == null) return;
            foreach (var fx in sides)
            {
                fx.charge.Stop();
                fx.contact.Stop();
                fx.whiff.Stop();
                fx.fall.Stop();
                foreach (var blade in fx.blade) blade.Stop();
                fx.splash.Stop();
                fx.embers.Stop();
                fx.job.Clear();
            }
            matchId = null;
        }

        // Each seat reuses one instance per effect. Sampling combat time keeps a
        // duplicate snapshot, paused editor or delayed network frame from replaying a hit.
        sealed class Burst
        {
            GameObject source;
            ParticleSystem system;
            ParticleSystem[] layers;
            int currentTick = -1;
            float sampledSeconds;

            public void Sample(GameObject prefab, Material material, Transform parent, int tick, float now,
                int duration, Vector3 position, Quaternion facing, float scale, uint seed, bool useAuthoredMaterials = false, bool follow = false)
            {
                float age = now - tick;
                if (!prefab || tick < 0 || age < 0 || age >= duration)
                {
                    Stop();
                    return;
                }
                if (system && source != prefab)
                {
                    Stop();
                    UnityEngine.Object.Destroy(system.gameObject);
                    system = null;
                }
                if (!system)
                {
                    source = prefab;
                    var instance = UnityEngine.Object.Instantiate(prefab, parent);
                    system = instance.GetComponent<ParticleSystem>();
                    layers = instance.GetComponentsInChildren<ParticleSystem>(true);
                    system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    foreach (var layer in layers)
                    {
                        var main = layer.main;
                        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                        if (!useAuthoredMaterials) main.startLifetimeMultiplier *= Mathf.Min(1f, duration / (float)MatchController.Hz);
                        main.playOnAwake = false;
                        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                        var renderer = layer.GetComponent<ParticleSystemRenderer>();
                        if (!useAuthoredMaterials || !renderer.sharedMaterial) renderer.sharedMaterial = material;
                    }
                }
                bool restart = currentTick != tick;
                if (restart)
                {
                    system.transform.SetPositionAndRotation(position, facing * prefab.transform.localRotation);
                    system.transform.localScale = prefab.transform.localScale * scale;
                    system.gameObject.SetActive(true);
                    system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    for (int i = 0; i < layers.Length; i++)
                        layers[i].randomSeed = seed + (uint)(tick * 31 + i);
                    currentTick = tick;
                    sampledSeconds = 0;
                }
                if (follow) system.transform.SetPositionAndRotation(position, facing * prefab.transform.localRotation);
                float seconds = age / MatchController.Hz;
                if (restart || seconds > sampledSeconds)
                {
                    system.Simulate(seconds - sampledSeconds, true, restart, false);
                    sampledSeconds = seconds;
                }
            }

            public void Stop()
            {
                if (currentTick < 0) return;
                system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                system.gameObject.SetActive(false);
                currentTick = -1;
            }
        }
    }
}
