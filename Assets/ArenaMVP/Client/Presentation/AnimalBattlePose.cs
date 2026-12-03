using UnityEngine;

namespace Pomapy
{
    // The pack animates a single mesh's transform, independent of its combat position.
    internal sealed class AnimalBattlePose
    {
        static readonly int Idle = Animator.StringToHash("Base Layer.Idle");
        static readonly int Jump = Animator.StringToHash("Base Layer.Jump");
        static readonly int Attack = Animator.StringToHash("Base Layer.Attack");
        readonly Transform visual, mount;
        readonly Animator animator;
        readonly BuildMotion motion;
        readonly Vector3 clipOrigin, meshFoot;
        readonly float modelScale, range;
        readonly LineRenderer trace;
        readonly MaterialPropertyBlock traceColor = new MaterialPropertyBlock();
        Quaternion? heading;
        public string AnimalId { get; }

        public AnimalBattlePose(Transform visual, FighterDefinition animal, Material strikeMaterial, BuildClips clips)
        {
            this.visual = visual;
            AnimalId = animal.animalId;
            range = animal.build.range;
            mount = new GameObject("Animation mount").transform;
            motion = new BuildMotion(visual, strikeMaterial, clips);
            mount.SetParent(motion.Body, false);
            var model = Object.Instantiate(animal.prefab, mount, false);
            animal.ApplyCoat(model);
            animator = model.GetComponent<Animator>();
            if (animal.animationOverride) animator.runtimeAnimatorController = animal.animationOverride;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.speed = 0;

            var mesh = model.GetComponent<MeshFilter>().sharedMesh;
            modelScale = Mathf.Min(1.28f / mesh.bounds.size.z, 1.25f / mesh.bounds.size.y);
            mount.localScale = Vector3.one * modelScale;
            meshFoot = new Vector3(mesh.bounds.center.x, mesh.bounds.min.y, mesh.bounds.center.z);
            Sample(Idle, 0);
            clipOrigin = animator.transform.localPosition;
            PlaceModel();
            trace = new GameObject("Strike trace").AddComponent<LineRenderer>();
            trace.transform.SetParent(visual.parent, false);
            trace.useWorldSpace = false;
            trace.sharedMaterial = strikeMaterial;
            trace.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trace.receiveShadows = false;
            trace.enabled = false;
        }

        public void Remove()
        {
            motion.Remove();
            if (trace)
            {
                trace.enabled = false;
                Object.Destroy(trace.gameObject);
            }
        }

        void Sample(int clip, float phase)
        {
            animator.Play(clip, 0, phase);
            animator.Update(0);
        }

        void PlaceModel()
        {
            // The imported mesh's pivot is off-centre. Keep its feet on the seat
            // even when a clip translates or rescales the source transform.
            var model = animator.transform;
            var foot = model.localPosition + model.localRotation * Vector3.Scale(meshFoot, model.localScale);
            float bounce = Mathf.Clamp((model.localPosition.y - clipOrigin.y) * modelScale * .32f, -.03f, .13f);
            mount.localPosition = -foot * modelScale + Vector3.up * bounce;
        }

        void ShowStrike(Seat seat, Vector3 aim, bool winding, float age, bool missed)
        {
            trace.enabled = winding || age < 12;
            if (!trace.enabled) return;
            // Anchor the swing at its server origin even if the next snapshot
            // already shows the attacker running away.
            trace.transform.SetPositionAndRotation(new Vector3(seat.strikeX, winding ? .035f : .42f, seat.strikeZ),
                Quaternion.LookRotation(aim));
            traceColor.SetColor("_BaseColor", winding ? new Color(1f,.46f,.14f) :
                missed ? new Color(.65f,.74f,.79f) : new Color(1f,.87f,.51f));
            trace.SetPropertyBlock(traceColor);
            trace.widthMultiplier = winding ? .035f : Mathf.Lerp(.095f, .012f, age / 12f);
            const int steps = 8;
            trace.positionCount = winding ? steps + 3 : steps + 1;
            if (winding) trace.SetPosition(0, Vector3.zero);
            float sweep = Mathf.Clamp01(age / 12f);
            for (int i = 0; i <= steps; i++)
            {
                float angle = winding ? Mathf.Lerp(-MatchController.AimHalfAngle, MatchController.AimHalfAngle, i/(float)steps)
                    : Mathf.Lerp(-44f, 10f, sweep) + 35f * i/steps;
                float radius = winding ? range : range * .73f;
                trace.SetPosition(i + (winding ? 1 : 0), Quaternion.Euler(0, angle, 0) * Vector3.forward * radius);
            }
            if (winding) trace.SetPosition(steps + 2, Vector3.zero);
        }

        public void Show(Seat seat, Seat enemy, int tick, float endingTicks, bool finished, int player)
        {
            Vector3 toward = new Vector3(enemy.x - seat.x, 0, enemy.z - seat.z).normalized;
            if (toward == Vector3.zero) toward = player == 0 ? Vector3.right : Vector3.left;
            var aim = new Vector3(seat.aimX, 0, seat.aimZ);
            if (aim == Vector3.zero) aim = toward;

            float strikeAge = Mathf.Min(seat.TicksSinceStrike(tick), tick - seat.lastMiss) + endingTicks;
            float hitAge = tick - seat.lastImpactTick + endingTicks;
            bool winding = seat.windupUntil >= tick;
            float windup = winding ? 1f - (seat.windupUntil - tick) / (float)MatchController.WindupTicks : 0;
            var step = new Vector3(seat.stepX, 0, seat.stepZ);
            const float minimumStrideStep = .005f;
            bool moving = step.sqrMagnitude >= minimumStrideStep * minimumStrideStep && !finished;
            // Face meaningful displacement, letting small radial corrections stay in the idle pose.
            Vector3 facing = moving ? step.normalized : winding || strikeAge < 16 ? aim : toward;
            int castAge = tick - seat.lastSkillTick;
            bool aimingCast = (SkillBuilds.Projectile(seat.skill) && castAge < 12) ||
                (seat.skill == SkillBuild.FireField && castAge < SkillBuilds.PlantTicks);
            if (!moving && seat.lastSkillTick >= 0 && castAge >= 0 && aimingCast)
            {
                var castAim = new Vector3(seat.job.toX-seat.job.fromX, 0, seat.job.toZ-seat.job.fromZ);
                if (castAim.sqrMagnitude > 0) facing = castAim.normalized;
            }
            float stride = Mathf.Repeat(seat.travelled / .78f, 1f);
            int clip = Idle;
            float phase = Mathf.Repeat((tick + endingTicks) / 38f, 1f);
            float pitch = 0, roll = 0, lift = 0;
            Vector3 offset = Vector3.zero;

            if (winding)
            {
                clip = Attack;
                phase = .18f * windup;
                pitch = -13f * windup;
                offset -= aim * (.05f + .12f * windup);
            }
            else if (strikeAge < 16 && !moving)
            {
                clip = Attack;
                phase = Mathf.Lerp(.22f, .98f, strikeAge / 16f);
                float contact = Mathf.Sin(Mathf.PI * Mathf.Clamp01((strikeAge + 2f) / 18f));
                offset += aim * (.25f * contact);
                pitch = 11f * contact;
            }
            else if (moving)
            {
                clip = Jump;
                phase = stride;
                float spring = Mathf.Sin(Mathf.PI * stride);
                bool fleeing = seat.actualMove is Move.Retreat or Move.DisengageLeft or Move.DisengageRight;
                lift = spring * (fleeing ? .07f : .045f);
                pitch = (fleeing ? 12f : 7f) * spring;
            }

            float recoil = seat.lastDamageTaken > 0 ? Mathf.Clamp01(1f - hitAge / 13f) : 0;
            offset -= toward * (.16f * recoil);
            roll += (player == 0 ? -1 : 1) * 13f * recoil;
            if (finished && seat.hp == 0)
            {
                float fall = Mathf.SmoothStep(0, 1, endingTicks / 20f);
                roll += 76f * fall;
                lift += .18f * fall;
            }

            Sample(clip, phase);
            PlaceModel();
            visual.localPosition = offset + Vector3.up * lift;
            var targetHeading = Quaternion.LookRotation(facing);
            heading = heading.HasValue
                ? Quaternion.RotateTowards(heading.Value, targetHeading, 720f * Time.unscaledDeltaTime)
                : targetHeading;
            visual.rotation = heading.Value * Quaternion.Euler(pitch, 0, roll);
            motion.Show(seat, tick + endingTicks);
            ShowStrike(seat, aim, winding, strikeAge, tick - seat.lastMiss < seat.TicksSinceStrike(tick));
        }
    }
}
