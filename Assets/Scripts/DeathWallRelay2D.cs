using System;
using UnityEngine;

public class DeathWallRelay2D : MonoBehaviour
{
    public event Action<Collider2D> OnPlayerHit;

    private void OnCollisionEnter2D(Collision2D collision) => OnPlayerHit?.Invoke(collision.collider);
    private void OnTriggerEnter2D(Collider2D other) => OnPlayerHit?.Invoke(other);
}