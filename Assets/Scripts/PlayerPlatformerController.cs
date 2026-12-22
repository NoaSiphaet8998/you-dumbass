using UnityEngine;

[RequireComponent(typeof(Rigidbody2D))]
public class PlayerPlatformerController : MonoBehaviour
{
    [Header("跑動設定")]
    [SerializeField] private float moveSpeed = 8f;
    [SerializeField] private float acceleration = 60f;
    [SerializeField] private float deceleration = 70f;

    [Header("跳躍與手感設定")]
    [SerializeField] private float jumpForce = 15f;
    [SerializeField] private float coyoteTime = 0.12f; // 土狼時間（秒）
    [SerializeField] private float jumpCutMultiplier = 0.5f; // 提早放開跳躍鍵時的垂直速度倍率
    [SerializeField] private float fallGravityMultiplier = 1.6f; // 下落時加重重力，讓跳躍更俐落

    [Header("地面偵測")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private Vector2 groundCheckSize = new Vector2(0.5f, 0.1f);
    [SerializeField] private LayerMask groundLayer;

    private Rigidbody2D rb;
    private float horizontalInput;
    private float coyoteTimerCounter;
    private bool isGrounded;
    private bool isFacingRight = true;

    private void Awake()
    {
        rb = GetComponent<Rigidbody2D>();
    }

    private void Update()
    {
        horizontalInput = Input.GetAxisRaw("Horizontal");
        HandleFlip();

        // 1. 地面偵測與土狼時間計時器
        isGrounded = Physics2D.OverlapBox(groundCheck.position, groundCheckSize, 0f, groundLayer);
        if (isGrounded)
        {
            coyoteTimerCounter = coyoteTime;
        }
        else
        {
            coyoteTimerCounter -= Time.deltaTime;
        }

        // 2. 按下跳躍鍵：只要在土狼時間內就允許跳躍
        if (Input.GetButtonDown("Jump") && coyoteTimerCounter > 0f)
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, jumpForce);
            coyoteTimerCounter = 0f; // 消耗土狼時間，避免連跳
        }

        // 3. 可變跳躍高度：角色正在往上飛時放開跳躍鍵，削減向上的速度
        if (Input.GetButtonUp("Jump") && rb.linearVelocity.y > 0f)
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, rb.linearVelocity.y * jumpCutMultiplier);
        }
    }

    private void FixedUpdate()
    {
        HandleHorizontalMovement();
        HandleBetterGravity();
    }

    private void HandleHorizontalMovement()
    {
        float targetSpeed = horizontalInput * moveSpeed;
        float speedDif = targetSpeed - rb.linearVelocity.x;
        float accelRate = (Mathf.Abs(targetSpeed) > 0.01f) ? acceleration : deceleration;
        float movement = speedDif * accelRate;

        rb.AddForce(movement * Vector2.right);
    }

    private void HandleBetterGravity()
    {
        // 往下掉時增加重力，減少「飄浮感」
        if (rb.linearVelocity.y < 0f)
        {
            rb.linearVelocity += Vector2.up * Physics2D.gravity.y * (fallGravityMultiplier - 1f) * Time.fixedDeltaTime;
        }
    }

    private void HandleFlip()
    {
        if (horizontalInput > 0f && !isFacingRight)
        {
            Flip();
        }
        else if (horizontalInput < 0f && isFacingRight)
        {
            Flip();
        }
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
        if (groundCheck == null) return;
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireCube(groundCheck.position, groundCheckSize);
    }
}
