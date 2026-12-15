using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Runs only after stock FlightDriver has entered the new owned save. Stock
    // assemblies and the exact source craft are pinned before this handoff.
    internal static class DockTargetBootstrap
    {
        internal static IEnumerator Generate(ChallengeParameters setup, Func<bool> owned, Func<bool> flightReady,
            Action<ConfigNode, DockTargetManifest> completed, Action<string> failed)
        {
            var priorCollisionBypass = CollisionEnhancer.bypass;
            Action<string> fail = reason =>
            {
                CollisionEnhancer.bypass = priorCollisionBypass;
                OrbitPhysicsManager.HoldVesselUnpack(1); // Do not leak the protected setup hold into later scenes.
                failed(reason);
            };
            var timeout = Stopwatch.StartNew();
            while (!flightReady() || !HighLogic.LoadedSceneIsFlight || FlightGlobals.fetch == null || FlightGlobals.ActiveVessel == null || !FlightGlobals.ActiveVessel.loaded)
            {
                if (!owned() || timeout.Elapsed.TotalSeconds > 60) { fail("Stock target flight initialization did not become ready within 60 seconds."); yield break; }
                yield return null;
            }
            Vessel target = FlightGlobals.ActiveVessel;
            try
            {
                if (!owned()) throw new InvalidOperationException("Target setup lost ownership of its one-off save.");
                var template = DockTargetRegistry.Match(setup);
                var inventory = DockTargetRegistry.SourceInventory(template);
                foreach (var part in target.parts)
                {
                    DockTargetRegistry.ConsumePart(template, inventory, part.partInfo == null ? null : part.partInfo.name);
                    // Stock ModuleEnginesFX derives from ModuleEngines; the stock
                    // generic finder includes assignable subclasses, not just exact types.
                    foreach (var engine in part.FindModulesImplementing<ModuleEngines>())
                        if (engine.EngineIgnited || engine.currentThrottle > 0 || engine.finalThrust > 0) throw new InvalidOperationException("A source engine unexpectedly ignited during protected initialization.");
                }
                DockTargetRegistry.RequireComplete(inventory);
                int passiveClamps = 0;
                foreach (var part in target.parts)
                    if (part.FindModulesImplementing<LaunchClamp>().Count > 0)
                    {
                        KspsrPassiveGroundClamp.MakePassive(part);
                        passiveClamps++;
                    }
                UnityEngine.Debug.Log("[KSPSR] Preserved source inventory for " + template.Name + ": parts=" + target.parts.Count +
                    ", passive original launch clamps=" + passiveClamps);
                if (target.GetCrewCount() != 0) throw new InvalidOperationException("Stock target initialization unexpectedly assigned crew.");
                var body = FlightGlobals.GetBodyByName("Kerbin");
                if (body == null || body.Radius != 600000d) throw new InvalidOperationException("Target initialization requires unmodified stock Kerbin.");
                Planetarium.SetUniversalTime(setup.initialUniversalTime);
                // Public stock Set Orbit path cleans landed/ground state and packs
                // the actual assembled vessel; no constructed VESSEL fields.
                // Debug Set Orbit uses an index into FlightGlobals.Bodies (not
                // a persistent REF identifier), and SMA is center radius in metres.
                int bodyIndex = FlightGlobals.Bodies.IndexOf(body);
                if (bodyIndex < 0) throw new InvalidOperationException("Stock Kerbin is not in the active body list.");
                double expectedSma = body.Radius + setup.targetAltitudeM;
                UnityEngine.Debug.Log("[KSPSR] SetShipOrbit request: bodyListIndex=" + bodyIndex + ", persistentBodyIndex=" + body.flightGlobalsIndex +
                    ", e=" + Number(setup.targetEccentricity) + ", SMA=" + Number(expectedSma) + ", altitudeM=" + Number(setup.targetAltitudeM) +
                    ", iDeg=" + Number(setup.targetInclinationDeg) + ", LANdeg=" + Number(setup.targetLanDeg) +
                    ", MNA rad=" + Number(setup.targetMeanAnomalyAtEpochRad) + ", argPeDeg=" + Number(setup.targetArgumentOfPeriapsisDeg));
                FlightGlobals.fetch.SetShipOrbit(selBodyIndex: bodyIndex, ecc: setup.targetEccentricity, sma: expectedSma,
                    inc: setup.targetInclinationDeg, LAN: setup.targetLanDeg, mna: setup.targetMeanAnomalyAtEpochRad,
                    argPe: setup.targetArgumentOfPeriapsisDeg, ObT: 0d);
                FloatingOrigin.ResetTerrainShaderOffset(); // Same follow-up as stock Debug Set Orbit.
                // A fresh launch may already be packed in ground IDLE mode.
                // Stock's PrepForOrbitSet skips packed vessels, so GoOnRails
                // cannot perform its usual transition to analytic orbital UPDATE.
                target.situation = Vessel.Situations.ORBITING;
                target.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
                target.orbitDriver.updateFromParameters();
                OrbitPhysicsManager.HoldVesselUnpack(600);
                VerifyOrbit(target, setup, "immediately after stock placement");
                VerifyInventory(target, template);
            }
            catch (Exception exception) { fail(exception.Message); yield break; }

            var orbitalSetup = Stopwatch.StartNew();
            while (true)
            {
                bool ready = false;
                try
                {
                    if (!owned() || FlightGlobals.ActiveVessel != target || target == null) throw new InvalidOperationException("Protected target setup vessel changed unexpectedly.");
                    // Keep the setup model on rails while animations initialize;
                    // the player receives no flight/staging/target control here.
                    // releaseAfter is a fixed-update count, not seconds. Keep
                    // the passive setup model packed through animation/frame stalls.
                    OrbitPhysicsManager.HoldVesselUnpack(600);
                    target.GoOnRails();
                    target.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
                    ready = true;
                    foreach (var part in target.parts)
                    {
                        foreach (var animation in part.FindModulesImplementing<ModuleAnimateGeneric>())
                        {
                            animation.allowAnimationWhileShielded = true;
                            // Do not retrigger stock cargo-door callbacks every frame.
                            if (animation.Progress < 0.999f && !animation.IsMoving()) animation.SetScalar(1f);
                            if (animation.Progress < 0.999f) ready = false;
                        }
                        if (part.rb != null) part.rb.angularVelocity = Vector3.zero;
                    }
                    target.angularVelocity = Vector3.zero;
                    target.angularVelocityD = Vector3d.zero;
                    // Let stock's two-second Set Orbit override cleanup finish
                    // before changing scenes. Real time includes setup; only
                    // the game clock waits until the player-ready blank VAB.
                    ready = ready && orbitalSetup.Elapsed.TotalSeconds > 2.5;
                    if (orbitalSetup.Elapsed.TotalSeconds > 45) throw new InvalidOperationException("Stock target deployment did not settle within 45 seconds.");
                }
                catch (Exception exception) { fail(exception.Message); yield break; }
                if (ready) break;
                yield return null;
            }
            try
            {
                VerifyOrbit(target, setup, "before stock target snapshot");
                VerifyInventory(target, DockTargetRegistry.Match(setup));
                // A KSP .craft stores individual PART rotations, not a top-level
                // vessel `rot`. Preserve the attitude produced by the stock
                // FlightDriver launch from this exact source and launch site.
                var stockAttitude = target.transform.rotation;
                double attitudeNorm = stockAttitude.x * stockAttitude.x + stockAttitude.y * stockAttitude.y +
                    stockAttitude.z * stockAttitude.z + stockAttitude.w * stockAttitude.w;
                if (!Finite(stockAttitude.x) || !Finite(stockAttitude.y) || !Finite(stockAttitude.z) ||
                    !Finite(stockAttitude.w) || Math.Abs(attitudeNorm - 1d) > 0.01)
                    throw new InvalidOperationException("Stock FlightDriver produced an invalid target attitude.");
                UnityEngine.Debug.Log("[KSPSR] Retaining stock target launch attitude: " +
                    stockAttitude.x.ToString("R", CultureInfo.InvariantCulture) + "," +
                    stockAttitude.y.ToString("R", CultureInfo.InvariantCulture) + "," +
                    stockAttitude.z.ToString("R", CultureInfo.InvariantCulture) + "," +
                    stockAttitude.w.ToString("R", CultureInfo.InvariantCulture));
                target.angularVelocity = Vector3.zero;
                target.angularVelocityD = Vector3d.zero;
                target.situation = Vessel.Situations.ORBITING;
                var node = new ConfigNode("VESSEL");
                target.BackupVessel().Save(node);
                DockTargetManifest manifest;
                node = DockingTargetSetup.PrepareSnapshot(setup, node, true, out manifest);
                CollisionEnhancer.bypass = priorCollisionBypass;
                OrbitPhysicsManager.HoldVesselUnpack(1);
                completed(node, manifest);
            }
            catch (Exception exception) { fail(exception.Message); }
        }
        private static void VerifyInventory(Vessel target, DockTargetTemplate template)
        {
            var inventory = DockTargetRegistry.SourceInventory(template);
            foreach (var part in target.parts)
            {
                DockTargetRegistry.ConsumePart(template, inventory, part.partInfo == null ? null : part.partInfo.name);
                if (part.PermanentGroundContact) throw new InvalidOperationException("Target retains a permanent ground anchor after protected setup.");
            }
            DockTargetRegistry.RequireComplete(inventory);
        }
        private static void VerifyOrbit(Vessel target, ChallengeParameters setup, string stage)
        {
            var orbit = target == null || target.orbitDriver == null ? null : target.orbitDriver.orbit;
            var body = target == null ? null : target.mainBody;
            var reference = orbit == null ? null : orbit.referenceBody;
            double expectedSma = 600000d + setup.targetAltitudeM;
            double altitude = orbit == null || reference == null ? double.NaN : orbit.semiMajorAxis - reference.Radius;
            double positionError = double.NaN, velocityError = double.NaN;
            if (orbit != null && reference != null)
            {
                // A circular/equatorial orbit may use equivalent angle values;
                // compare the seeded physical state, including phase/epoch,
                // rather than rejecting a stock angle canonicalization.
                var expected = new Orbit(setup.targetInclinationDeg, setup.targetEccentricity, expectedSma,
                    setup.targetLanDeg, setup.targetArgumentOfPeriapsisDeg, setup.targetMeanAnomalyAtEpochRad,
                    setup.targetEpochUniversalTime, reference);
                double now = Planetarium.GetUniversalTime();
                positionError = (orbit.getRelativePositionAtUT(now) - expected.getRelativePositionAtUT(now)).magnitude;
                velocityError = (orbit.getOrbitalVelocityAtUT(now) - expected.getOrbitalVelocityAtUT(now)).magnitude;
            }
            var actual = "stage=" + stage + ", body=" + (body == null ? "<null>" : body.bodyName) +
                ", orbitBody=" + (reference == null ? "<null>" : reference.bodyName) +
                ", e=" + Number(orbit == null ? double.NaN : orbit.eccentricity) +
                ", iDeg=" + Number(orbit == null ? double.NaN : orbit.inclination) +
                ", LANdeg=" + Number(orbit == null ? double.NaN : orbit.LAN) +
                ", argPeDeg=" + Number(orbit == null ? double.NaN : orbit.argumentOfPeriapsis) +
                ", SMA=" + Number(orbit == null ? double.NaN : orbit.semiMajorAxis) +
                ", orbitalAltitudeM=" + Number(altitude) +
                ", cachedVesselAltitudeM=" + Number(target == null ? double.NaN : target.altitude) +
                ", mode=" + (target == null || target.orbitDriver == null ? "<null>" : target.orbitDriver.updateMode.ToString()) +
                ", packed=" + (target != null && target.packed) + ", expectedSMA=" + Number(expectedSma) +
                ", expectedAltitudeM=" + Number(setup.targetAltitudeM) +
                ", periapsisAltitudeM=" + Number(orbit == null ? double.NaN : orbit.PeA) +
                ", apoapsisAltitudeM=" + Number(orbit == null ? double.NaN : orbit.ApA) +
                ", allowedPeMinM=" + Number(DockOrbitPolicy.MinimumPeriapsisAltitudeM) + ", allowedApMaxM=" + Number(DockOrbitPolicy.MaximumApoapsisAltitudeM) +
                ", seededPositionErrorM=" + Number(positionError) + ", seededVelocityErrorMps=" + Number(velocityError);
            if (orbit == null || body == null || reference == null || body != reference || body.bodyName != "Kerbin" || body.Radius != 600000d ||
                !Finite(altitude) || !DockOrbitPolicy.Matches(setup, new DockOrbitObservation {
                    eccentricity = orbit.eccentricity, inclinationDeg = orbit.inclination, smaM = orbit.semiMajorAxis,
                    periapsisAltitudeM = orbit.PeA, apoapsisAltitudeM = orbit.ApA, lanDeg = orbit.LAN, argumentOfPeriapsisDeg = orbit.argumentOfPeriapsis,
                    seededPositionErrorM = positionError, seededVelocityErrorMps = velocityError }))
            {
                UnityEngine.Debug.LogError("[KSPSR] Target orbit mismatch: " + actual);
                throw new InvalidOperationException("Stock target orbit differs from the seeded Kerbin setup. " + actual);
            }
            UnityEngine.Debug.Log("[KSPSR] Target orbit verified: " + actual);
        }
        private static string Number(double value) { return value.ToString("R", CultureInfo.InvariantCulture); }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }

    }
}
