using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Vrar.Fleet;
using Vrar.Presentation;

namespace Vrar.Tests
{
    /// <summary>
    /// Verify imported recordings, spatial turbine emitters, and mode changes
    /// in the world soundscape.
    /// </summary>
    public class WorldAudioTests
    {
        private readonly List<GameObject> _roots = new List<GameObject>();
        private float _captureDeltaTime;

        [SetUp]
        public void SetUp()
        {
            _captureDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = 1f / 60f;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _captureDeltaTime;

            foreach (GameObject root in _roots)
            {
                if (root != null)
                {
                    Object.DestroyImmediate(root);
                }
            }

            _roots.Clear();
        }

        private WorldAudio CreateAudio(bool withListener = true)
        {
            var host = new GameObject("AudioHost");
            if (withListener)
            {
                host.AddComponent<AudioListener>();
            }

            _roots.Add(host);
            return host.AddComponent<WorldAudio>();
        }

        private PlayerAvatar CreateAvatar()
        {
            var host = new GameObject("Avatar");
            _roots.Add(host);
            host.transform.position = Vector3.zero;
            return host.AddComponent<PlayerAvatar>();
        }

        [UnityTest]
        public IEnumerator WorldClipsLoadAndTheWindLoops()
        {
            WorldAudio audio = CreateAudio();
            yield return null;

            Assert.That(audio.FootstepClip, Is.Not.Null, "walking needs a footstep");
            Assert.That(audio.FootstepClip.samples, Is.GreaterThan(0));
            Assert.That(audio.JumpClip, Is.Not.Null, "jumping needs a take-off sound");
            Assert.That(audio.LandClip, Is.Not.Null, "landing needs an impact");
            Assert.That(audio.DroneClip, Is.SameAs(Resources.Load<AudioClip>("WorldSounds/DroneRotor")));
            Assert.That(audio.DroneClip.length, Is.GreaterThan(5f));
            Assert.That(Resources.Load<AudioClip>("WorldSounds/Cattle01"), Is.Not.Null);
            Assert.That(Resources.Load<AudioClip>("WorldSounds/Sheep02"), Is.Not.Null);
            Assert.That(audio.TurbineClip, Is.Not.Null, "a machine needs an operating hum");
            Assert.That(audio.AnimalClip, Is.Not.Null, "the herds need a call");
            Assert.That(audio.WindClip, Is.Not.Null, "the site needs an ambient bed");
            Assert.That(audio.WindSource, Is.Not.Null);
            Assert.That(audio.WindSource.isPlaying, Is.True, "the wind bed loops from the start");
        }

        [UnityTest]
        public IEnumerator EachMachineGetsASpatialHum()
        {
            WorldAudio audio = CreateAudio();
            var turbines = new List<TurbineView>
            {
                new TurbineView
                {
                    Info = new TurbineInfo { id = "T1" },
                    WorldPosition = new Vector3(0f, 0f, 0f)
                },
                new TurbineView
                {
                    Info = new TurbineInfo { id = "T2" },
                    WorldPosition = new Vector3(430f, 0f, 0f)
                }
            };

            audio.Bind(null, turbines);
            yield return null;

            Assert.That(audio.TurbineSourceCount, Is.EqualTo(2),
                "one hum per machine, so the nearest one dominates");
        }

        [UnityTest]
        public IEnumerator TheDroneLoopFollowsTheFlightMode()
        {
            WorldAudio audio = CreateAudio(withListener: false);
            PlayerAvatar avatar = CreateAvatar();
            yield return null;

            audio.Bind(avatar, null);
            Assert.That(audio.DroneSource, Is.Not.Null);
            Assert.That(audio.DroneSource.clip, Is.SameAs(audio.DroneClip));

            avatar.SetDroneMode(true);
            for (int i = 0; i < 10; i++)
            {
                yield return null;
            }

            Assert.That(audio.DroneSource.volume, Is.GreaterThan(0.01f),
                "flying must fade the rotors in");

            avatar.SetDroneMode(false);
            yield return null;
            Assert.That(audio.DroneSource.volume, Is.GreaterThan(0.002f),
                "the release should fade instead of cutting the loop");
            for (int i = 0; i < 45; i++)
            {
                yield return null;
            }

            Assert.That(audio.DroneSource.isPlaying, Is.False,
                "walking must stop the rotors");
        }
    }
}
