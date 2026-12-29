using System.Collections.Generic;
using UnityEngine;

public sealed class RuntimeProbe : MonoBehaviour
{
    private int ticks;
    private readonly List<int> readings = new List<int> { 2, 4, 6 };
    private readonly Dictionary<string, int> counts = new Dictionary<string, int> { ["seen"] = 3 };
    public bool Ready { get; private set; } = true;
    public int Unsafe => throw new System.Exception("Unexpected getter call");
    private void FixedUpdate() => ticks++;
}
