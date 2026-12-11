using System;
using System.Collections.Generic;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Tracks which drills contributed to the pending dig batch and deposits the removed rock's equivalent resources
    /// (Ore on planets via ResourceMap; ModuleAsteroidResource or Ore on asteroids) into their vessels' tanks on commit.
    /// Excess beyond tank capacity is discarded as tailings so tunnels never stall when tanks are full.
    /// </summary>
    public sealed class DigYield
    {
        private readonly List<(ModuleAsteroidDigger Digger, double Weight)> _pending = new List<(ModuleAsteroidDigger, double)>();
        private readonly List<(ModuleAsteroidDigger Digger, double Weight)> _batch = new List<(ModuleAsteroidDigger, double)>();

        public void Add(ModuleAsteroidDigger digger, double weight)
        {
            if (digger == null || !(weight > 0)) return;
            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].Digger == digger) { _pending[i] = (digger, _pending[i].Weight + weight); return; }
            _pending.Add((digger, weight));
        }

        public void Clear() { _pending.Clear(); _batch.Clear(); }

        private double TakeBatch()
        {
            _batch.Clear();
            double total = 0;
            for (int i = 0; i < _pending.Count; i++)
            {
                var e = _pending[i];
                if (e.Digger != null && e.Digger.part != null && e.Digger.vessel != null)
                {
                    _batch.Add(e);
                    total += e.Weight;
                }
            }
            _pending.Clear();
            return total;
        }

        /// <summary>Distributes removed asteroid resource mass (metric tons) across the drills that dug this batch.</summary>
        public void DepositAsteroid(ModuleVolumetricAsteroid rock, double removedResourceTons, Double3 cutCenter = default)
        {
            double totalW = TakeBatch();
            if (rock == null || rock.part == null || !(removedResourceTons > 0) || !(totalW > 0)) return;
            // If the asteroid uses a ResourceTemplate (+ optional 3D VeinField), blend primary + vein resources at the dig site
            if (rock.Template != null)
            {
                var mix = rock.Template.ResourceMix(cutCenter);
                if (mix.Count > 0)
                {
                    foreach (var kv in mix)
                        if (kv.Value > 0) DepositAcrossBatch(kv.Key, removedResourceTons * kv.Value, totalW);
                    return;
                }
            }
            var resMods = rock.part.FindModulesImplementing<ModuleSpaceObjectResource>();
            double sumAbund = 0;
            if (resMods != null)
                foreach (var r in resMods)
                    if (r != null && !string.IsNullOrEmpty(r.resourceName) && r.abundance > 0) sumAbund += r.abundance;

            if (sumAbund > 0)
            {
                foreach (var r in resMods)
                {
                    if (r == null || string.IsNullOrEmpty(r.resourceName) || !(r.abundance > 0)) continue;
                    DepositAcrossBatch(r.resourceName, removedResourceTons * (r.abundance / sumAbund), totalW);
                }
            }
            else
            {
                DepositAcrossBatch("Ore", removedResourceTons, totalW);
            }
        }

        /// <summary>Distributes removed planetary rock volume (m^3) as Ore using ResourceMap abundance and Settings.PlanetRockDensity.</summary>
        public void DepositPlanet(PlanetTerrain t, double removedVolumeM3)
        {
            double totalW = TakeBatch();
            if (t == null || t.Body == null || !(removedVolumeM3 > 0) || !(totalW > 0) || !(Settings.PlanetRockDensity > 0)) return;
            PartResourceDefinition oreDef = PartResourceLibrary.Instance?.GetDefinition("Ore");
            if (oreDef == null || !(oreDef.density > 0)) return;
            ResourceMap map = ResourceMap.Instance;
            if (map == null) return;
            for (int i = 0; i < _batch.Count; i++)
            {
                ModuleAsteroidDigger d = _batch[i].Digger;
                double share = _batch[i].Weight / totalW;
                double vol = removedVolumeM3 * share;
                float abund = map.GetAbundance(new AbundanceRequest
                {
                    BodyId = t.Body.flightGlobalsIndex,
                    Latitude = d.vessel.latitude,
                    Longitude = d.vessel.longitude,
                    ResourceName = "Ore",
                    ResourceType = HarvestTypes.Planetary,
                    CheckForLock = false,
                });
                if (!(abund > 0)) continue;
                double oreTons = vol * Settings.PlanetRockDensity * abund;
                double units = oreTons / oreDef.density;
                if (units > 0)
                {
                    double got = -d.part.RequestResource(oreDef.id, -units, ResourceFlowMode.ALL_VESSEL);
                    if (got > 0) d.AddCollected(got);
                }
            }
        }

        private void DepositAcrossBatch(string resourceName, double massTons, double totalW)
        {
            PartResourceDefinition def = PartResourceLibrary.Instance?.GetDefinition(resourceName);
            if (def == null || !(def.density > 0)) return;
            double totalUnits = massTons / def.density;
            if (!(totalUnits > 0)) return;
            for (int i = 0; i < _batch.Count; i++)
            {
                ModuleAsteroidDigger d = _batch[i].Digger;
                double units = totalUnits * (_batch[i].Weight / totalW);
                if (!(units > 0)) continue;
                double got = -d.part.RequestResource(def.id, -units, ResourceFlowMode.ALL_VESSEL);
                if (got > 0) d.AddCollected(got);
            }
        }
    }
}
