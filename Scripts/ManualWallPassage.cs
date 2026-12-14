using BigAmbitions.InputSystem;
using UI.InteriorDesigner;
using UnityEngine;
using UnityEngine.AI;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        private OffMeshLink _manualPassage;
        private Vector3 _manualDestination;
        private float _manualPassageDeadline;

        private bool CanUseManualPassages(PlayerController player)
            => !_blueprintCreator && _nativeRemovals.Count != 0 && AttachedRegistrationIsCurrent
                && !InteriorDesignerUI.IsOpen && CanWalk(player)
                && player.Character.navmeshAgent.agentTypeID == 0;

        private static Vector3 PassageInput(Vector2 input, Transform camera)
        {
            if (input.sqrMagnitude < .05f || camera == null) return Vector3.zero;
            Vector3 forward = Vector3.ProjectOnPlane(camera.forward, Vector3.up);
            return (forward * input.y + Vector3.Cross(Vector3.up, forward) * input.x).normalized;
        }

        internal bool ContinueManualPassage(PlayerController player)
        {
            if (_manualPassage == null) return false;
            if (!CanUseManualPassages(player))
            {
                _manualPassage = null;
                return false;
            }
            var agent = player.Character.navmeshAgent;
            if (Time.unscaledTime >= _manualPassageDeadline
                || !agent.pathPending && (!agent.hasPath || agent.pathStatus != NavMeshPathStatus.PathComplete)
                || (agent.nextPosition - _manualDestination).sqrMagnitude <= .04f
                || (agent.destination - _manualDestination).sqrMagnitude > .04f)
            {
                _manualPassage = null;
                return false;
            }
            if (!agent.isOnOffMeshLink)
            {
                var camera = GameManager.GetMainCamera();
                Vector3 heading = PassageInput(PlayerAction.Move.Vector(), camera == null ? null : camera.transform);
                Vector3 remaining = Vector3.ProjectOnPlane(_manualDestination - agent.nextPosition, Vector3.up);
                if (Vector3.Dot(heading, remaining.normalized) < .3f
                    || !NativeWallRemoval.PassageIsClear(agent.nextPosition, _manualDestination))
                {
                    agent.ResetPath();
                    _manualPassage = null;
                    return false;
                }
            }
            return true;
        }

        internal void TryManualPassage(PlayerController player)
        {
            if (!CanUseManualPassages(player)) return;
            var camera = GameManager.GetMainCamera();
            TryStartManualPassage(player.Character.navmeshAgent,
                PassageInput(PlayerAction.Move.Vector(), camera == null ? null : camera.transform));
        }

        private void TryStartManualPassage(NavMeshAgent agent, Vector3 heading)
        {
            if (heading == Vector3.zero) return;
            if (agent.isOnOffMeshLink || !agent.Raycast(agent.nextPosition + heading * .3f, out _)) return;
            Vector3 position = agent.nextPosition;
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            if (!FindManualPassage(position, heading, filter, out var selected, out var destination)
                || !agent.SetDestination(destination)) return;
            _manualPassage = selected;
            _manualDestination = destination;
            _manualPassageDeadline = Time.unscaledTime + 3f;
        }

        private bool FindManualPassage(Vector3 position, Vector3 heading, NavMeshQueryFilter filter,
            out OffMeshLink passage, out Vector3 endpoint)
        {
            NavMeshPath path = null;
            float best = float.PositiveInfinity;
            Vector3 destination = default;
            OffMeshLink selected = null;
            foreach (var removal in _nativeRemovals)
                foreach (var link in removal.Passages)
                {
                    if (link == null || !link.activated || !link.isActiveAndEnabled) continue;
                    Consider(link, link.startTransform.position, link.endTransform.position);
                    Consider(link, link.endTransform.position, link.startTransform.position);
                }
            passage = selected;
            endpoint = destination;
            return selected != null;

            void Consider(OffMeshLink link, Vector3 from, Vector3 to)
            {
                float distance = (position - from).sqrMagnitude;
                if (distance >= best || !MatchesManualPassage(position, heading, from, to)
                    || !NativeWallRemoval.PassageIsClear(position, to)) return;
                path ??= new NavMeshPath();
                if (!NavMesh.CalculatePath(position, to, filter, path) || path.status != NavMeshPathStatus.PathComplete) return;
                foreach (var corner in path.corners)
                    if (!MatchesPassageCorridor(corner, from, to)) return;
                best = distance;
                destination = to;
                selected = link;
            }
        }

        private static bool MatchesManualPassage(Vector3 position, Vector3 heading, Vector3 from, Vector3 to)
        {
            Vector3 axis = Vector3.ProjectOnPlane(to - from, Vector3.up).normalized;
            return Vector3.Dot(axis, heading) > .65f && (position - from).sqrMagnitude < .64f
                && Mathf.Abs(position.y - from.y) < .2f
                && Mathf.Abs(Vector3.Dot(position - from, Vector3.Cross(axis, Vector3.up))) < .32f;
        }

        private static bool MatchesPassageCorridor(Vector3 corner, Vector3 from, Vector3 to)
        {
            Vector3 axis = to - from;
            float t = Mathf.Clamp01(Vector3.Dot(corner - from, axis) / axis.sqrMagnitude);
            return (corner - Vector3.Lerp(from, to, t)).sqrMagnitude < .64f;
        }
    }
}
