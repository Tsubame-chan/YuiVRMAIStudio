using System;
using System.Collections.Generic;
using UnityEngine;

namespace YuiPhysicalAI.Avatar
{
    // Retarget once per clip and rig. Unity's muscle solver can translate the
    // hips even for a wrist-only clip. Keep only the selected local rotations.
    internal sealed class YuiHumanoidGesture
    {
        readonly Transform[] bones;
        readonly Quaternion[] rotation;
        readonly int frames;
        readonly float[] lag;
        readonly Transform root, leftElbow, rightElbow, leftHand, rightHand;
        public readonly float Duration, Weight;

        public YuiHumanoidGesture(Animator rig, YuiGestureLibrary.Track track)
        {
            if (track.frames < 2 || track.frames > 240 || track.muscles == null || track.samples == null ||
                track.muscles.Length > HumanTrait.MuscleCount || track.samples.Length != track.frames * track.muscles.Length ||
                !(track.duration > 0 && track.duration <= 10) || !(track.weight > 0 && track.weight <= 1))
                throw new ArgumentException("Invalid gesture data");
            foreach (float value in track.samples)
                if (!(value >= -1 && value <= 1)) throw new ArgumentException("Invalid muscle value");
            Duration = track.duration;
            Weight = track.weight;
            frames = track.frames;
            var targets = new List<Transform>();
            var delays = new List<float>();
            foreach (int muscle in track.muscles)
            {
                if (muscle < 0 || muscle >= HumanTrait.MuscleCount) throw new ArgumentException("Invalid muscle");
                var id = (HumanBodyBones)HumanTrait.BoneFromMuscle(muscle);
                if (!IsUpperBody(id)) throw new ArgumentException("Unexpected gesture channel " + id);
                var bone = rig.GetBoneTransform(id);
                if (!bone || targets.Contains(bone)) continue;
                targets.Add(bone);
                float delay = 0;
                if (id == HumanBodyBones.LeftUpperArm || id == HumanBodyBones.RightUpperArm) delay = .04f;
                if (id == HumanBodyBones.LeftLowerArm || id == HumanBodyBones.RightLowerArm) delay = .082f;
                if (id == HumanBodyBones.LeftHand || id == HumanBodyBones.RightHand) delay = .13f;
                if (id >= HumanBodyBones.LeftThumbProximal && id <= HumanBodyBones.RightLittleDistal) delay = .155f;
                delays.Add(delay);
            }
            if (targets.Count == 0) throw new ArgumentException("No compatible upper body joints");
            bones = targets.ToArray();
            lag = delays.ToArray();
            root = rig.transform;
            leftElbow = rig.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            rightElbow = rig.GetBoneTransform(HumanBodyBones.RightLowerArm);
            if (targets.Contains(leftElbow)) leftHand = rig.GetBoneTransform(HumanBodyBones.LeftHand);
            if (targets.Contains(rightElbow)) rightHand = rig.GetBoneTransform(HumanBodyBones.RightHand);
            rotation = new Quaternion[frames*bones.Length];
            var hierarchy = rig.GetComponentsInChildren<Transform>(true);
            var initial = new LocalPose[hierarchy.Length];
            for (int i=0;i<hierarchy.Length;i++) initial[i]=new LocalPose(hierarchy[i]);
            try
            {
                using (var solver = new HumanPoseHandler(rig.avatar,rig.transform))
                {
                    var pose = new HumanPose();
                    solver.GetHumanPose(ref pose);
                    for (int f=0;f<frames;f++)
                    {
                        for (int j=0;j<track.muscles.Length;j++)
                            pose.muscles[track.muscles[j]] = track.samples[f*track.muscles.Length+j];
                        solver.SetHumanPose(ref pose);
                        for (int j=0;j<bones.Length;j++)
                            rotation[f*bones.Length+j]=bones[j].localRotation;
                    }
                }
            }
            finally
            {
                for (int i=0;i<hierarchy.Length;i++) initial[i].Restore(hierarchy[i]);
            }
        }

        internal static bool IsUpperBody(HumanBodyBones b) =>
            b == HumanBodyBones.Spine || b == HumanBodyBones.Chest || b == HumanBodyBones.UpperChest ||
            b == HumanBodyBones.Neck || b == HumanBodyBones.Head ||
            (b >= HumanBodyBones.LeftShoulder && b <= HumanBodyBones.RightHand) ||
            (b >= HumanBodyBones.LeftThumbProximal && b <= HumanBodyBones.RightLittleDistal);

        // A single attack and release. Sample the steady portion only after
        // the hands have left their fitted rest position.
        public void Apply(float age, float fade)
        {
            // The shoulder initiates the reach. The forearm follows and
            // fingers settle last. Leave longer to lower than to raise.
            float up = Mathf.Min(Duration*.34f,.81f);
            float down = Mathf.Min(Duration*.39f,.97f);
            float progress = Mathf.InverseLerp(up*.69f,Duration-down*.60f,age);
            float f = Mathf.Lerp(progress, Mathf.SmoothStep(0,1,progress),.39f)*(frames-1);
            int first = Mathf.Min((int)f,frames-2);
            float arc = 0;
            for (int j=0;j<bones.Length;j++)
            {
                var bone = bones[j];
                if (!bone) continue;
                int index = first*bones.Length+j;
                var q=Quaternion.Slerp(rotation[index],rotation[index+bones.Length],f-first);
                float delay = Mathf.Min(up*.24f,lag[j]);
                float rise = (age-delay)/up;
                float settle = (Duration-age-(.16f-delay)*.65f)/down;
                float envelope = fade*Mathf.SmoothStep(0,1,Mathf.Min(rise,settle));
                bone.localRotation=Quaternion.Slerp(bone.localRotation,q,Weight*envelope);
                if (bone == rightElbow || bone == leftElbow) arc = Mathf.Sin(Mathf.PI*envelope);
            }
            // Slerping a relaxed arm directly to a bent elbow can sweep the
            // fingers outside the portrait view. Route only the transition
            // through the space in front, preserving the authored contact pose.
            GuideForearm(leftElbow,leftHand,-root.right,arc);
            GuideForearm(rightElbow,rightHand,root.right,arc);
        }

        private void GuideForearm(Transform elbow, Transform hand, Vector3 outward, float arc)
        {
            if (!elbow || !hand || arc <= .001f) return;
            var delta = hand.position-elbow.position;
            if (delta.sqrMagnitude<1e-9f) return;
            var direction = delta.normalized;
            float lateral = Vector3.Dot(direction,outward);
            float mix = Mathf.Clamp01(lateral*3.5f)*arc;
            if (mix<=.001f) return;
            Vector3 target = direction + (root.forward - outward*1.08f)*lateral;
            var correction = Quaternion.FromToRotation(direction,target);
            elbow.rotation = Quaternion.Slerp(Quaternion.identity,correction,mix)*elbow.rotation;
        }

        readonly struct LocalPose
        {
            readonly Vector3 position, scale;
            readonly Quaternion rotation;
            public LocalPose(Transform t) { position=t.localPosition; rotation=t.localRotation; scale=t.localScale; }
            public void Restore(Transform t) { t.localPosition=position; t.localRotation=rotation; t.localScale=scale; }
        }
    }
}
