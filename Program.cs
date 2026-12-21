using System.Text;
using System.Threading.RateLimiting;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var connectionString = cfg.GetConnectionString("AeroAuth")
    ?? throw new InvalidOperationException("ConnectionStrings:AeroAuth is not configured.");
var jwtKey = cfg["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key is not configured. Use 'dotnet user-secrets set Jwt:Key <value>'.");
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:Key must contain at least 32 bytes.");
if (!builder.Environment.IsDevelopment() && jwtKey.Contains("DEV-ONLY", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("A development JWT key cannot be used outside Development.");
if (string.IsNullOrWhiteSpace(cfg["Jwt:Issuer"] ) || string.IsNullOrWhiteSpace(cfg["Jwt:Audience"]))
    throw new InvalidOperationException("Jwt:Issuer and Jwt:Audience must be configured.");

builder.Services.AddSingleton<IDbConnectionFactory>(_ => new SqlConnectionFactory(connectionString));
builder.Services.AddSingleton<INotifier, LogNotifier>();
builder.Services.AddSingleton<NotificationHelper>();
builder.Services.AddSingleton<PdfDocumentService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddSingleton<CaaslExpiryWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CaaslExpiryWorker>());
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "AeroAuth API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        In = ParameterLocation.Header, Name = "Authorization",
        Description = "Paste the token returned by /api/auth/dev-login."
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        { new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
          Array.Empty<string>() }
    });
});

// Authentication: JWT bearer. In production replace the token issuer with your organization's identity
// provider (Entra ID / ADFS) and keep the same "sub" / "role" / "org" claims, or map the signed-in
// identity to a row in dbo.Users on every request.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            if (string.IsNullOrEmpty(context.Token) && context.Request.Cookies.TryGetValue("AeroAuth.Session", out var cookieToken))
                context.Token = cookieToken;
            return Task.CompletedTask;
        }
    };
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = cfg["Jwt:Issuer"],
        ValidateAudience = true, ValidAudience = cfg["Jwt:Audience"],
        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
        NameClaimType = "name", RoleClaimType = "role"
    };
});

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("AdminQA", p => p.RequireRole("AdminQA"));
    o.AddPolicy("Internal", p => p.RequireRole("AdminQA", "InternalQA"));
});

builder.Services.AddCors(o => o.AddPolicy("portal", p =>
{
    var origins = cfg.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
    p.WithOrigins(origins)
        .AllowAnyHeader()
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
        .AllowCredentials();
}));

var app = builder.Build();

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
    if (!app.Environment.IsDevelopment())
    {
        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; object-src 'none'; img-src 'self' data: https://fonts.gstatic.com; font-src 'self' https://fonts.gstatic.com; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; script-src 'self'; connect-src 'self'";
    }
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseDefaultFiles();
app.UseStaticFiles();

// One place that turns database and security errors into clean API responses.
app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, title) = ex switch
    {
        UnauthorizedAccessException => (StatusCodes.Status403Forbidden, ex.Message),
        SqlException { Number: 2627 or 2601 } => (StatusCodes.Status409Conflict, "A record with the same unique value already exists."),
        SqlException { Number: 547 } => (StatusCodes.Status400BadRequest, "A rule was violated: a related record is missing, belongs to another organization, or a value is not allowed."),
        SqlException { Number: >= 51000 and <= 51005 } => (StatusCodes.Status403Forbidden, "Audit, history and remark records are append-only."),
        _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.")
    };
    if (status == 500) app.Logger.LogError(ex, "Unhandled exception");
    ctx.Response.StatusCode = status;
    await ctx.Response.WriteAsJsonAsync(new ProblemDetails { Status = status, Title = title });
}));

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("portal");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
