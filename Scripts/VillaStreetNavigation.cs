using Helpers;
using UI.InteriorDesigner;
using UnityEngine;
using UnityEngine.AI;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        // BuildingManager switches the player to this agent at the Hamptons plot boundary.
        private const int CityPedestrianAgent = 1479372276;
        private PlayerController _streetWalker;
        private Address _streetOrigin;
        private Vector3 _streetDestination;

        internal sealed class StreetWalk
        {
            internal Vector3 Gate, Destination;
            internal Address Origin;
        }

        private static bool CanWalk(PlayerController player)
        {
            if (player == null || player.Character == null || player.NavigationDisabled) return false;
            var agent = player.Character.navmeshAgent;
            return agent != null && agent.isActiveAndEnabled && agent.isOnNavMesh;
        }

        // Some Hamptons road meshes are interactive bridge entities. While indoors
        // MouseController dispatches the click to the entity instead of to the ground.
        internal bool ClickVillaRoad(ViewBlockingEntity road)
        {
            if (road.gameObject.layer != LayerHelper.GroundLayerIndex || !Input.GetMouseButtonUp(0)
                || CityMap.IsOpen || GameManager.HasInputSelected() || GameManager.IsAnyMiniGameActive()
                || BigAmbitions.PlacementSystem.PlacementSystem.IsInPlacementMode) return false;
            var camera = GameManager.GetMainCamera();
            if (camera == null) return false;
            var ray = camera.ScreenPointToRay(Input.mousePosition);
            if (!Physics.Raycast(ray, out var hit, 800f, LayerHelper.mouseGroundMask)
                || hit.transform != road.transform || EditedVillaOutside(hit.point) == null) return false;
            var player = InstanceBehavior<GameManager>.Instance.playerController;
            if (!CanWalk(player) || VehicleHelper.IsInsideVehicle()) return false;
            player.SetNewDestination(hit.point, true);
            return true;
        }

        private CityHamptonsHouseController EditedVillaOutside(Vector3 destination)
        {
            if (_blueprintCreator || _locked || !IsHouse || !AttachedRegistrationIsCurrent
                || InteriorDesignerUI.IsOpen) return null;
            var manager = InstanceBehavior<BuildingManager>.Instance;
            if (!(manager.cityBuildingController is CityHamptonsHouseController house)
                || house == null || house.hamptonsHouse == null || house.hamptonsHouse.plotBounds == null
                || house.entranceDoors == null || house.building == null || !HasPlanChanges(manager.building.Address)) return null;
            var bounds = house.hamptonsHouse.plotBounds;
            var local = bounds.transform.InverseTransformPoint(destination);
            if (Mathf.Abs(local.x) <= bounds.size.x / 2 && Mathf.Abs(local.z) <= bounds.size.z / 2) return null;
            return house;
        }

        internal StreetWalk FindStreetWalk(PlayerController player, Vector3 destination)
        {
            var house = EditedVillaOutside(destination);
            if (house == null || !CanWalk(player) || VehicleHelper.IsInsideVehicle()) return null;
            var bounds = house.hamptonsHouse.plotBounds;
            var agent = player.Character.navmeshAgent;
            if (agent.agentTypeID == CityPedestrianAgent) return null;
            var city = new NavMeshQueryFilter { agentTypeID = CityPedestrianAgent, areaMask = agent.areaMask };
            if (!NavMesh.SamplePosition(destination, out var street, 3f, city)) return null;
            var path = new NavMeshPath();
            float shortest = float.PositiveInfinity;
            Vector3 waypoint = default;
            foreach (var entrance in house.entranceDoors)
            {
                if (entrance == null || entrance.doorTransform == null) continue;
                var gate = bounds.transform.InverseTransformPoint(entrance.doorTransform.position);
                // Gate transforms can face along the fence. Use the nearest side of the rotated plot.
                if (bounds.size.x / 2 - Mathf.Abs(gate.x) < bounds.size.z / 2 - Mathf.Abs(gate.z))
                    gate.x = Mathf.Sign(gate.x) * (Mathf.Max(Mathf.Abs(gate.x), bounds.size.x / 2) + 2);
                else
                    gate.z = Mathf.Sign(gate.z) * (Mathf.Max(Mathf.Abs(gate.z), bounds.size.z / 2) + 2);
                if (!NavMesh.SamplePosition(bounds.transform.TransformPoint(gate), out var exit, 1.5f,
                        PlayerController.navMeshQueryFilter)
                    || !agent.CalculatePath(exit.position, path) || path.status != NavMeshPathStatus.PathComplete)
                    continue;
                float distance = PathLength(path);
                if (!NavMesh.CalculatePath(exit.position, street.position, city, path)
                    || path.status != NavMeshPathStatus.PathComplete) continue;
                distance += PathLength(path);
                if (distance >= shortest) continue;
                shortest = distance;
                waypoint = exit.position;
            }
            return float.IsPositiveInfinity(shortest) ? null : new StreetWalk
                { Gate = waypoint, Origin = house.building.Address, Destination = street.position };
        }

        internal void BeginStreetWalk(PlayerController player, StreetWalk walk)
        {
            CancelStreetWalk();
            _streetWalker = player;
            _streetOrigin = walk.Origin;
            _streetDestination = walk.Destination;
            player.PlayerChangedNavigation.AddListener(CancelStreetWalk);
        }

        private static float PathLength(NavMeshPath path)
        {
            var corners = path.corners;
            float length = 0;
            for (int i = 1; i < corners.Length; i++) length += Vector3.Distance(corners[i - 1], corners[i]);
            return length;
        }

        private void CheckStreetWalk()
        {
            if (_streetWalker == null) return;
            if (!BuildingManager.IsInsideBuilding || !AttachedRegistrationIsCurrent || !CanWalk(_streetWalker))
            {
                CancelStreetWalk();
                return;
            }
            var agent = _streetWalker.Character.navmeshAgent;
            if (!agent.pathPending && (!agent.hasPath || agent.pathStatus != NavMeshPathStatus.PathComplete))
                CancelStreetWalk();
        }

        private void CancelStreetWalk()
        {
            if (_streetWalker != null) _streetWalker.PlayerChangedNavigation.RemoveListener(CancelStreetWalk);
            _streetWalker = null;
            _streetOrigin = null;
        }
    }
}
