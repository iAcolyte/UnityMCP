using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;
using static UnityMCP.Editor.Utilities.ObjectIdUtilities;

namespace UnityMCP.Editor.Tools
{
    public static class InspectPhysics
    {
        [MCPTool("inspect_physics", "Read 3D bodies, colliders and joints. Pass two collider IDs to check penetration " +
            "and collision filters. Omit IDs for the project layer matrix.", Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Inspect(
            [MCPParam("target_id", "Scene GameObject or component ID.")] long targetId = 0,
            [MCPParam("other_id", "Optional second collider or GameObject ID.")] long otherId = 0,
            [MCPParam("include_children", "Include inactive descendants in single-object inspection.")] bool children = false)
        {
            if (targetId == 0 && otherId == 0)
                return Enumerable.Range(0, 32).Select(layer => new
                {
                    layer, name = LayerMask.LayerToName(layer),
                    collides_with = Enumerable.Range(0, 32).Where(i => !Physics.GetIgnoreLayerCollision(layer, i)).ToArray()
                }).ToArray();

            var go = Resolve(targetId, out var selected);
            if (otherId != 0)
            {
                var other = Resolve(otherId, out var second);
                return Pair(Choose(go, selected), Choose(other, second));
            }

            var parts = children ? go.GetComponentsInChildren<Component>(true) : go.GetComponents<Component>();
            var components = parts.Where(c => c is Rigidbody || c is Collider || c is Joint).Take(101).ToArray();
            return new
            {
                is_playing = Application.isPlaying, truncated = components.Length > 100,
                components = components.Take(100).Select(Describe).ToArray()
            };
        }

        private static GameObject Resolve(long id, out Collider selected)
        {
            var obj = FindById(id);
            selected = obj as Collider;
            var go = obj is Component c ? c.gameObject : obj as GameObject;
            if (!go || !go.scene.isLoaded) throw MCPException.InvalidParams("Expected a loaded scene object.");
            return go;
        }

        private static Collider Choose(GameObject go, Collider selected)
        {
            if (selected) return selected;
            var shapes = go.GetComponents<Collider>();
            if (shapes.Length != 1) throw MCPException.InvalidParams("Specify an individual 3D collider ID.");
            return shapes[0];
        }

        private static float[] V(Vector3 v) => new[] { v.x, v.y, v.z };

        private static object Describe(Component part)
        {
            object data;
            if (part is Rigidbody rb)
                data = new
                {
                    rb.mass, rb.isKinematic, rb.useGravity, rb.detectCollisions,
                    constraints = rb.constraints.ToString(), collision_mode = rb.collisionDetectionMode.ToString(),
                    sleeping = rb.IsSleeping(), center_of_mass = V(rb.worldCenterOfMass),
#if UNITY_6000_0_OR_NEWER
                    velocity = V(rb.linearVelocity),
#else
                    velocity = V(rb.velocity),
#endif
                    angular_velocity = V(rb.angularVelocity),
                    accumulated_force = V(rb.GetAccumulatedForce()), accumulated_torque = V(rb.GetAccumulatedTorque())
                };
            else if (part is Joint joint)
                data = new
                {
                    connected_body = GetId(joint.connectedBody), joint.enableCollision, joint.breakForce, joint.breakTorque,
                    anchor = V(joint.anchor), connected_anchor = V(joint.connectedAnchor),
                    current_force = Application.isPlaying && joint.gameObject.activeInHierarchy ? V(joint.currentForce) : null,
                    current_torque = Application.isPlaying && joint.gameObject.activeInHierarchy ? V(joint.currentTorque) : null
                };
            else
            {
                var col = (Collider)part;
                data = new
                {
                    col.enabled, col.isTrigger, body = GetId(col.attachedRigidbody),
                    bounds_center = V(col.bounds.center), bounds_size = V(col.bounds.size),
                    include_layers = col.includeLayers.value, exclude_layers = col.excludeLayers.value,
                    priority = col.layerOverridePriority
                };
            }
            return new { id = GetId(part), gameobject_id = GetId(part.gameObject), part.name,
                type = part.GetType().Name, part.gameObject.layer, part.gameObject.activeInHierarchy, data };
        }

        private static bool Supported(Collider c) => c is BoxCollider || c is SphereCollider ||
            c is CapsuleCollider || (c is MeshCollider mesh && mesh.convex);

        private static object Pair(Collider a, Collider b)
        {
            if (a == b) throw MCPException.InvalidParams("Choose two distinct colliders.");
            var notes = new List<string>();
            var ra = a.attachedRigidbody;
            var rb = b.attachedRigidbody;
            if (!a.enabled || !b.enabled || !a.gameObject.activeInHierarchy || !b.gameObject.activeInHierarchy)
                notes.Add("inactive_or_disabled");
            if (ra && ra == rb) notes.Add("same_body");
            if ((ra && !ra.detectCollisions) || (rb && !rb.detectCollisions)) notes.Add("body_collisions_disabled");
            if (a.gameObject.scene.GetPhysicsScene() != b.gameObject.scene.GetPhysicsScene()) notes.Add("different_physics_scenes");
            if (a.isTrigger || b.isTrigger) notes.Add("trigger_only");
            if ((!ra || ra.isKinematic) && (!rb || rb.isKinematic)) notes.Add("no_dynamic_body");
            if (Physics.GetIgnoreLayerCollision(a.gameObject.layer, b.gameObject.layer)) notes.Add("layers_ignored");
            if (Physics.GetIgnoreCollision(a, b)) notes.Add("pair_ignored");
            if (a.includeLayers != 0 || a.excludeLayers != 0 || b.includeLayers != 0 || b.excludeLayers != 0 ||
                (ra && (ra.includeLayers != 0 || ra.excludeLayers != 0)) ||
                (rb && (rb.includeLayers != 0 || rb.excludeLayers != 0))) notes.Add("check_layer_overrides");
            if (ra && rb && (Blocks(ra, rb) || Blocks(rb, ra))) notes.Add("joint_disables_collision");

            bool? overlap = null;
            Vector3 direction = default;
            float distance = 0;
            if (Supported(a) || Supported(b))
                overlap = Physics.ComputePenetration(a, a.transform.position, a.transform.rotation,
                    b, b.transform.position, b.transform.rotation, out direction, out distance);
            else notes.Add("unsupported_shape_pair");
            return new { first = GetId(a), second = GetId(b), overlap, notes,
                separation = overlap == true ? V(direction * distance) : null };
        }

        private static bool Blocks(Rigidbody a, Rigidbody b) =>
            a.GetComponents<Joint>().Any(j => j.connectedBody == b && !j.enableCollision);
    }
}
