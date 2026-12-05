using UnityEngine;

/// <summary>
/// Side-view camera that follows the robot.
/// Right-drag = orbit, mouse wheel = zoom (handled through IMGUI events, so no input package is needed).
/// </summary>
public class SimCamera : MonoBehaviour
{
    public Transform follow;
    Vector3 pivot = new Vector3(2f, 0.3f, 0f);
    float yaw = 12f, pitch = 14f, distance = 4.5f;

    public void Follow(Transform t, bool snap)
    {
        follow = t;
        if (snap && t != null) pivot = t.position;
    }

    public void ResetView() { yaw = 12f; pitch = 14f; distance = 4.5f; }

    public void Orbit(Vector2 delta)
    {
        yaw += delta.x * 0.25f;
        pitch = Mathf.Clamp(pitch + delta.y * 0.25f, -5f, 85f);
    }

    public void Zoom(float scroll) => distance = Mathf.Clamp(distance * (scroll > 0f ? 1.1f : 0.9f), 1.5f, 40f);

    void LateUpdate()
    {
        if (follow != null)
            pivot = Vector3.Lerp(pivot, follow.position, 1f - Mathf.Exp(-8f * Time.unscaledDeltaTime));
        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        transform.SetPositionAndRotation(pivot - rot * Vector3.forward * distance, rot);
    }
}
