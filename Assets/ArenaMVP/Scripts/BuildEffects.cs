using UnityEngine;

namespace Pomapy
{
    internal sealed partial class BattleEffects
    {
        [SerializeField] GameObject fireball, fireArea, snow, leaves, burning;
        static readonly Color Cinder = new Color(1f,.36f,.08f);
        static readonly Color Ice = new Color(.45f,.93f,1f);
        static readonly Color Leaf = new Color(.54f,1f,.46f);

        sealed class JobEffects
        {
            public readonly Burst travel = new Burst(), field = new Burst(), impact = new Burst(), burn = new Burst();
            public LineRenderer boundary, bolt;
            public ParticleSystem ward;
            public readonly ParticleSystem.Particle[] motes = new ParticleSystem.Particle[58];

            public void Clear()
            {
                travel.Stop();
                field.Stop();
                impact.Stop();
                burn.Stop();
                if (boundary) boundary.enabled = false;
                if (bolt) bolt.enabled = false;
                if (ward) ward.gameObject.SetActive(false);
            }
        }

        LineRenderer Stroke(string name, Transform parent)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.useWorldSpace = true;
            line.sharedMaterial = particleMaterial;
            line.numCapVertices = 3;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        void ShowJob(JobEffects fx, Seat s, Transform parent, int tick, float aftermath, bool finished, uint seed)
        {
            var j = s.job;
            var center = new Vector3(j.toX,.055f,j.toZ);
            float age = tick - s.lastSkillTick;
            float flightAge = age - SkillBuilds.ThrowTicks;
            bool flying = !finished && SkillBuilds.Projectile(s.skill) && j.flightTicks > 0 && j.endFlight < 0 && flightAge >= 0 && flightAge <= j.flightTicks;
            bool frost = s.skill == SkillBuild.Frost;
            Vector3 from = new Vector3(j.fromX,.64f,j.fromZ);
            Vector3 to = center + Vector3.up*.585f;
            float t = j.flightTicks > 0 ? Mathf.Clamp01(flightAge / j.flightTicks) : 0;
            var head = Vector3.Lerp(from,to,t);
            var along = (to-from).normalized;
            var bearing = along == Vector3.zero ? Quaternion.identity : Quaternion.LookRotation(along);
            fx.travel.Sample(frost ? snow : fireball, particleMaterial, parent, flying ? s.lastSkillTick + SkillBuilds.ThrowTicks : -1,
                tick, j.flightTicks+1, head, bearing, frost ? .037f : .08f, seed, follow:true);
            if (flying)
            {
                if (!fx.bolt) fx.bolt = Stroke("Spell projectile",parent);
                var bolt = fx.bolt;
                bolt.enabled = true;
                bolt.startColor = frost ? Ice : Cinder;
                bolt.endColor = Color.white;
                bolt.startWidth = frost ? .13f : .04f;
                bolt.endWidth = frost ? .018f : .20f;
                bolt.positionCount = 2;
                bolt.SetPosition(0,head-along*Mathf.Min(.52f,Vector3.Distance(from,head)));
                bolt.SetPosition(1,head);
            }
            else if (fx.bolt) fx.bolt.enabled = false;
            fx.impact.Sample(frost ? hit : knockout, particleMaterial, parent,
                SkillBuilds.Projectile(s.skill) ? j.impactTick : -1, tick + aftermath, 24,
                new Vector3(j.impactX,.53f,j.impactZ), Quaternion.identity, frost ? .18f : .09f, seed);
            fx.burn.Sample(burning, particleMaterial, parent, !finished && j.burnLeft > 0 ? j.nextBurn - SkillBuilds.BurnPeriod : -1,
                tick, SkillBuilds.BurnPeriod+1, new Vector3(s.x,.38f,s.z), Quaternion.identity, .065f, seed, follow:true);

            bool grove = s.skill == SkillBuild.Grove;
            bool zone = !finished && (grove || s.skill == SkillBuild.FireField) && s.lastSkillTick >= 0 && age < SkillBuilds.ZoneDuration;
            int ignite = zone ? s.lastSkillTick + SkillBuilds.ZoneDelay : -1;
            fx.field.Sample(grove ? leaves : fireArea, particleMaterial, parent, ignite, tick,
                SkillBuilds.ZoneDuration-SkillBuilds.ZoneDelay, center, Quaternion.identity, grove ? .10f : .27f, seed);
            if (zone)
            {
                if (!fx.boundary) fx.boundary = Stroke("Skill radius",parent);
                var ring = fx.boundary;
                ring.enabled = true;
                ring.loop = true;
                var hue = grove ? Leaf : Cinder;
                float pulse = age < SkillBuilds.ZoneDelay ? age / SkillBuilds.ZoneDelay :
                    1f - Mathf.Repeat((age - SkillBuilds.ZoneDelay) / SkillBuilds.ZonePeriod,1f);
                ring.startColor = ring.endColor = Color.Lerp(hue,Color.white,.55f*pulse);
                ring.startWidth = ring.endWidth = .032f + .046f*pulse;
                ring.positionCount = 48;
                float radius = grove ? SkillBuilds.GroveRadius : SkillBuilds.FieldRadius;
                for (int i = 0; i < ring.positionCount; i++)
                {
                    float a = 2*Mathf.PI*i/ring.positionCount;
                    ring.SetPosition(i,center + new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*radius);
                }
            }
            else if (fx.boundary) fx.boundary.enabled = false;
            if (!finished) ShowWard(fx,s,parent,tick);
            else if (fx.ward) fx.ward.gameObject.SetActive(false);
        }

        // Two crossing bands of shield sparks. Feed the native particle system from the
        // authoritative clock so the lattice and the block flash freeze on the same frame.
        void ShowWard(JobEffects fx, Seat s, Transform parent, int tick)
        {
            int sinceBlock = tick - s.job.blockTick;
            bool flash = s.job.blockTick >= 0 && sinceBlock < 12;
            if (s.skill != SkillBuild.Knight || (tick >= s.job.guardUntil && !flash))
            {
                if (fx.ward && fx.ward.gameObject.activeSelf) fx.ward.gameObject.SetActive(false);
                return;
            }
            if (!fx.ward)
            {
                var system = new GameObject("Aegis lattice").AddComponent<ParticleSystem>();
                system.transform.SetParent(parent,false);
                system.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = system.main;
                main.playOnAwake = false;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.maxParticles = fx.motes.Length;
                var emission = system.emission;
                emission.enabled = false;
                system.GetComponent<ParticleSystemRenderer>().sharedMaterial = particleMaterial;
                fx.ward = system;
            }
            var ward = fx.ward;
            if (!ward.gameObject.activeSelf) ward.gameObject.SetActive(true);
            if (!ward.isPaused) { ward.Play(false); ward.Pause(false); }
            ward.transform.position = new Vector3(s.x,.60f,s.z);
            float age = (tick - s.lastSkillTick) / (float)MatchController.Hz;
            float flare = flash ? 1f - sinceBlock/12f : 0;
            int count = fx.motes.Length;
            for (int i = 0; i < count; i++)
            {
                int band = i % 2;
                float a = 2 * Mathf.PI * (i/2) / (count/2) + age*(band == 0 ? 1.9f : -1.4f);
                var disk = new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                var tilt = Quaternion.Euler(band == 0 ? 55 : -55,0,0);
                var point = tilt * disk * (.83f + .12f*flare);
                fx.motes[i] = new ParticleSystem.Particle {
                    position = point, startSize = .052f + .075f*flare,
                    startColor = Color.Lerp(band == 0 ? new Color(.36f,.83f,1f) : new Color(.99f,.80f,.41f),
                        Color.white,flare), startLifetime = 10f, remainingLifetime = 10f
                };
            }
            ward.SetParticles(fx.motes,count);
        }
    }
}
