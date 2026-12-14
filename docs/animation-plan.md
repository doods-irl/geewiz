# Animation: IK now, active ragdoll next

## Built: IK layer (IKRig)

Pipeline: `Animator` -> `PoseMixer` -> `ModelPose` -> `IKRig.Apply` -> `SkinnedModel.Skin`. The rig works in model space with the entity's world matrix, so it needs no changes to clips, controllers or root motion.

- `Animation/IK/IkMaths.cs`: law-of-cosines two-bone solve with a pole, FABRIK, shortest-arc turns, turn limiting, exponential easing.
- `Animation/IK/PoseIk.cs`: `ModelPose` extensions (`RotateWorld`, `SolveTwoBone`, `SolveChain`, `AimChain`). Quaternions follow System.Numerics (`q_world = q_parent * q_local`).
- `Animation/IK/HumanoidBones.cs`: bone-name finder (word-split regex; side from left/right/l/r tokens or an L/R suffix).
- `Animation/IK/IKRig.cs`: feet (probe from the ankle at base+StepUp, offset clamped to [-StepDown, StepUp], plant weight from ankle height over the bind height, pelvis target = lowest foot offset eased), look (shares `(i+1)^2` along Spine/Chest/Neck/Head, `LookRange` limit), hands (two-bone to a target, per-hand weight).
- `Animation/IK/HumanoidModel.cs`: procedural 19-bone `builtin:Humanoid` with a Walk clip.
- Ground probing: `IKRig.Probe` (static delegate; tests override it), default is terrain height plus a physics raycast in Play mode.
- Tests: `IkTests.cs` (14). Demo: `IK Demo.scene`, built by `IkDemoSceneBuilder` (`GEEWIZ_BUILD_IKDEMO=1`).

Rules learned: positive foot offsets must always apply (a swinging foot sank into stairs when scaled by the plant weight); negative offsets are scaled by plant.

## Built: active ragdoll (Ragdoll)

`Animation/Ragdoll/RagdollDefinition.cs` makes 17 parts from the humanoid bones (shapes, joint limits, masses, torque limits; bone-local so any pose works); `PhysicsWorld.Ragdolls.cs` owns the Jolt side (`RagdollBody`: bodies, swing-twist and hinge constraints, a group filter that stops parts two joints apart colliding, contact counts per part, grips); `Ragdoll.cs` is the component, called by the Animator after IK.

How it works, and what we learned:
- Jolt's C bindings expose no swing-twist or six-DOF motor state, so the muscles are ours: each step every joint is pulled to its animated relative rotation with a critically damped spring by **turning everything below the joint one way and the rest of the body the other, each side as a rigid group** (momentum shared by inertia). Applying the reaction torque to the parent part alone was unstable whenever the two parts' inertias differed (a head on a neck); this is stable at any ratio.
- Gravity on what hangs below a joint is held up by the same muscle; torque is capped per joint (`MaxTorque`, scaled by mass and size).
- A real balance controller was not stable enough: legs cannot carry the body through a walk with torque-limited joints. So while the animation is in charge the body is **weightless and held at the animated pelvis** (force on every part, a turn of the whole body); weight and the hold fade out as it loses balance (Stumbling 0.6, Falling 1).
- States: Standing, Stumbling, Falling, Lying, GettingUp. Entering from a hit (`Hit` spreads 70% of the impulse over the whole body, 30% on the part), from the pelvis being pushed too far, from lean, or from the capture point leaving the feet.
- Stepping: in Stumbling the work pose is re-rooted at the physical pelvis (upright, facing the way it faces) and the foot nearest the capture point is IK'd to it (`PoseIk.SolveTwoBone`); the muscles then swing the leg there. Steps help small stumbles only.
- Getting up: the parts are eased to the animation's pose (teleport blend), then **the body is rebuilt** (a teleported swing-twist keeps bad state: the spine drifted to its limit afterwards).
- A foot standing on the ground gets no ankle muscle (the ground is its own muscle).
- Ragdoll parts are known to queries as the character (`Item.IsRagdoll`): rays and sweeps hit them; no contact or trigger events are sent for them; they never collide with their own object's colliders. The contact callbacks must never call the locking body interface (it deadlocks the step).
- Tests: `RagdollTests.cs` (16). Demo: `Ragdoll Demo.scene` (`GEEWIZ_BUILD_RAGDOLLDEMO=1`), `Shover` script.

## Next

1. Real recovery from big shoves: alternate steps, a controller on the swing leg, ankle strategy.
2. Fall and get-up animations to blend with, and hit reactions per part.
3. Non-humanoid rigs (quadrupeds), carrying and grabbing with both hands, ragdolls that stay on moving platforms.
