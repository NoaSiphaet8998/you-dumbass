using UnityEngine;

[RequireComponent(typeof(Rigidbody2D))]
public class PlayerPlatformerController : MonoBehaviour
{
    public GameManager gameManager;

    [Header("跑動設定")]
    [SerializeField] private float moveSpeed = 8f;
    [SerializeField] private float acceleration = 60f;
    [SerializeField] private float deceleration = 70f;

    [Header("跳躍與手感設定")]
    [SerializeField] private float jumpForce = 15f;
    [SerializeField] private float coyoteTime = 0.12f;
    [SerializeField] private float jumpBufferTime = 0.12f;
    [SerializeField] private float jumpCutMultiplier = 0.5f;

    [Tooltip("Extra gravity multiplier while moving up (prevents moon-like ascent).")]
    [SerializeField] private float ascendGravityMultiplier = 1.8f;
    [Tooltip("Extra gravity multiplier while falling.")]
    [SerializeField] private float fallGravityMultiplier = 2.6f;
    [Tooltip("Slightly lower gravity right around the jump apex for crispness.")]
    [SerializeField] private float apexThreshold = 1.5f;
    [SerializeField] private float apexGravityMultiplier = 1.1f;
    [SerializeField] private float maxFallSpeed = 24f;

    [Header("地面與防貼牆偵測")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private Vector2 groundCheckSize = new Vector2(0.5f, 0.1f);
    [SerializeField] private LayerMask groundLayer;

    [SerializeField] private Transform wallCheck;
    [SerializeField] private Vector2 wallCheckSize = new Vector2(0.12f, 0.7f);
    [SerializeField] private PhysicsMaterial2D frictionlessMaterial;

    private Rigidbody2D rb;
    private Collider2D col;
    private float horizontalInput;
    private float coyoteTimerCounter;
    private float jumpBufferCounter;
    private bool isGrounded;
    private bool isTouchingWall;
    private bool isFacingRight = true;

    private void Awake()
    {
        rb = GetComponent<Rigidbody2D>();
        col = GetComponent<Collider2D>();

        if (frictionlessMaterial != null && col != null)
        {
            col.sharedMaterial = frictionlessMaterial;
        }
    }

    private void Update()
    {
        horizontalInput = Input.GetAxisRaw("Horizontal");
        HandleFlip();

        // 1. Ground & coyote time
        isGrounded = groundCheck != null &&
                     Physics2D.OverlapBox(groundCheck.position, groundCheckSize, 0f, groundLayer);

        if (isGrounded)
            coyoteTimerCounter = coyoteTime;
        else
            coyoteTimerCounter -= Time.deltaTime;

        gameManager.SetAnimatorMovement(Mathf.Abs(rb.linearVelocity.x), isGrounded);

        // 2. Wall check (in facing direction)
        isTouchingWall = wallCheck != null &&
                         Physics2D.OverlapBox(wallCheck.position, wallCheckSize, 0f, groundLayer);

        // 3. Jump buffer
        if (Input.GetButtonDown("Jump"))
            jumpBufferCounter = jumpBufferTime;
        else
            jumpBufferCounter -= Time.deltaTime;

        // 4. Variable jump height (release early to cut upward velocity)
        if (Input.GetButtonUp("Jump") && rb.linearVelocity.y > 0f)
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, rb.linearVelocity.y * jumpCutMultiplier);
        }
    }

    private void FixedUpdate()
    {
        HandleHorizontalMovement();
        HandleJumpExecution();
        HandleBetterGravity();
    }

    private void HandleHorizontalMovement()
    {
        float input = horizontalInput;

        // Prevent pushing into a wall while airborne (stops wall-sticking / snagging)
        if (!isGrounded && isTouchingWall && Mathf.Abs(input) > 0.01f)
        {
            float facingDir = isFacingRight ? 1f : -1f;
            if (Mathf.Sign(input) == facingDir)
            {
                input = 0f;
            }
        }

        float targetSpeed = input * moveSpeed;
        float speedDif = targetSpeed - rb.linearVelocity.x;
        float accelRate = (Mathf.Abs(targetSpeed) > 0.01f) ? acceleration : deceleration;

        // Smoothly approach target horizontal velocity without runaway AddForce buildup
        float newX = Mathf.MoveTowards(rb.linearVelocity.x, targetSpeed, accelRate * Time.fixedDeltaTime);
        if (Mathf.Abs(speedDif) < 0.01f && Mathf.Abs(targetSpeed) < 0.01f)
        {
            newX = 0f;
        }

        rb.linearVelocity = new Vector2(newX, rb.linearVelocity.y);
    }

    private void HandleJumpExecution()
    {
        if (jumpBufferCounter > 0f && coyoteTimerCounter > 0f)
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, jumpForce);
            jumpBufferCounter = 0f;
            coyoteTimerCounter = 0f;
        }
    }

    private void HandleBetterGravity()
    {
        float vy = rb.linearVelocity.y;
        float multiplier;

        if (Mathf.Abs(vy) <= apexThreshold && !isGrounded)
        {
            multiplier = apexGravityMultiplier;
        }
        else if (vy > 0f)
        {
            multiplier = ascendGravityMultiplier;
        }
        else
        {
            multiplier = fallGravityMultiplier;
        }

        float extraGravity = Physics2D.gravity.y * (multiplier - 1f) * Time.fixedDeltaTime;
        vy += extraGravity;

        if (vy < -maxFallSpeed)
        {
            vy = -maxFallSpeed;
        }

        rb.linearVelocity = new Vector2(rb.linearVelocity.x, vy);
    }

    private void HandleFlip()
    {
        if (horizontalInput > 0f && !isFacingRight) Flip();
        else if (horizontalInput < 0f && isFacingRight) Flip();
    }

    private void Flip()
    {
        isFacingRight = !isFacingRight;
        Vector3 scale = transform.localScale;
        scale.x *= -1f;
        transform.localScale = scale;
    }

    private void OnDrawGizmosSelected()
    {
        if (groundCheck != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireCube(groundCheck.position, groundCheckSize);
        }

        if (wallCheck != null)
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(wallCheck.position, wallCheckSize);
        }
    }
}