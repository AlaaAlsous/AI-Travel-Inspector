using System.ClientModel;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using AI_Travel_Inspector.Admin;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Repositories;
using AI_Travel_Inspector.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

DotNetEnv.Env.Load();

const long MaxDocumentSizeBytes = 20 * 1024 * 1024;
const int MaxChatHistoryTurns = 40;

var builder = WebApplication.CreateBuilder(args);

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCUMENT_ENDPOINT")))
    builder.Services.AddSingleton<IDocumentAnalysisService, LocalDocumentAnalysisService>();
else
    builder.Services.AddSingleton<IDocumentAnalysisService, DocumentAnalysisService>();

builder.Services.AddSingleton(UsageLimits.FromEnvironment());
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<GenerativeAiService>();
builder.Services.AddHttpClient<LiveOffers>(client => client.MaxResponseContentBufferSize = 5 * 1024 * 1024)
    .UseSocketsHttpHandler((handler, _) => handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5))
    .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient<WebPrices>(client => client.MaxResponseContentBufferSize = 5 * 1024 * 1024)
    .UseSocketsHttpHandler((handler, _) => handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5))
    .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<ITravelRepository, JsonTravelRepository>();
builder.Services.AddSingleton<IUserRepository, JsonUserRepository>();
builder.Services.AddSingleton<IAiUsageRepository, JsonAiUsageRepository>();
builder.Services.AddSingleton<IInviteRepository, JsonInviteRepository>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<AdminService>();
builder.Services.AddHostedService<AdminApi>();

// Stored with the trips, so users stay logged in after a new deploy.
builder.Services.AddDataProtection()
    .SetApplicationName("AI-Travel-Inspector")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "Data", "keys")));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "travel-session";
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var users = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
            if (context.Principal is { } user && await users.ExistsAsync(GetUserId(user)))
                return;

            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "Too many attempts. Try again in a few minutes." }, token);
    };
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        GetClientAddress(context),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(15) }));
});

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Browsers and proxies check for a newer version, so a deploy is visible at once.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/api/auth/me", async (ClaimsPrincipal user, AuthService authService) => Results.Ok(new
{
    username = user.Identity?.Name,
    email = user.Identity?.IsAuthenticated == true ? (await authService.GetAsync(GetUserId(user)))?.Email : null,
    registrationCodeRequired = authService.RegistrationCodeRequired,
    registrationClosed = authService.RegistrationClosed,
}));

app.MapPost("/api/auth/register", async (AuthRequest request, AuthService authService, HttpContext context) =>
{
    var (user, error) = await authService.RegisterAsync(
        request.Email ?? "", request.Username ?? "", request.Password ?? "", request.Code ?? "");
    if (user is null)
        return Results.BadRequest(new { error });

    await SignInAsync(context, user);
    return Results.Ok(new { username = user.Username });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/login", async (AuthRequest request, AuthService authService, HttpContext context) =>
{
    var user = await authService.LoginAsync(request.Username ?? "", request.Password ?? "");
    if (user is null)
        return Results.Json(new { error = "Wrong email, username or password." }, statusCode: StatusCodes.Status401Unauthorized);

    await SignInAsync(context, user);
    return Results.Ok(new { username = user.Username });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/email", async (AuthRequest request, AuthService authService, ClaimsPrincipal user) =>
{
    var error = await authService.SetEmailAsync(GetUserId(user), request.Email ?? "", request.Password ?? "");
    return error is null ? Results.NoContent() : Results.BadRequest(new { error });
}).RequireAuthorization().RequireRateLimiting("auth");

app.MapPost("/api/auth/logout", async (HttpContext context) =>
{
    await context.SignOutAsync();
    return Results.NoContent();
});

var api = app.MapGroup("/api").RequireAuthorization();

api.MapPost("/analyze", async (
    IFormFile file,
    IDocumentAnalysisService documentService,
    ILogger<Program> logger) =>
{
    if (file.Length == 0)
        return Results.BadRequest(new { error = "No file selected." });

    if (file.Length > MaxDocumentSizeBytes)
        return Results.BadRequest(new { error = "Files must be 20 MB or smaller." });

    var allowedExtensions = new[]
    {
        ".pdf", ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff"
    };

    var extension = Path.GetExtension(file.FileName).ToLowerInvariant();

    if (!allowedExtensions.Contains(extension))
        return Results.BadRequest(new
        {
            error = "File type not supported. Allowed: pdf, jpg, jpeg, png, bmp, tif, tiff."
        });

    using var stream = file.OpenReadStream();

    try
    {
        var result = await documentService.ExtractTextAsync(stream, extension);

        if (string.IsNullOrWhiteSpace(result.Text))
            return Results.UnprocessableEntity(new
            {
                error = "No readable text was found in this document."
            });

        return Results.Ok(new
        {
            fileName = file.FileName,
            pageCount = result.PageCount,
            text = result.Text,
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Document extraction failed");
        return Results.Problem(
            title: "Document extraction failed",
            detail: "The document could not be processed. Check the service configuration and try again.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
})
    .DisableAntiforgery()
    .WithMetadata(new RequestSizeLimitAttribute(MaxDocumentSizeBytes + 1_048_576));

api.MapPost("/travel", async (
    PlanRequest request,
    GenerativeAiService generativeService,
    ITravelRepository repository,
    SettingsStore settings,
    ILogger<Program> logger,
    ClaimsPrincipal user) =>
{
    if (request.Documents is null || request.Documents.Count == 0)
        return Results.BadRequest(new { error = "No documents provided." });

    if (request.Documents.Any(document => document is null || string.IsNullOrWhiteSpace(document.Text)))
        return Results.BadRequest(new { error = "Each document must contain extracted text." });

    try
    {
        var userId = GetUserId(user);
        var space = await repository.CheckSpaceAsync(new TravelPlan { UserId = userId, Documents = request.Documents });
        if (space != StorageResult.Allowed)
            return NotSaved(space, settings.Current);

        var plan = await generativeService.BuildPlanAsync(userId, request.Documents);
        plan.UserId = userId;
        var saved = await repository.AddAsync(plan);
        return saved == StorageResult.Allowed ? Results.Ok(plan) : NotSaved(saved, settings.Current);
    }
    catch (AiLimitReachedException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status429TooManyRequests);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Could not build a trip plan");
        return Results.Problem(
            title: "Could not build the trip plan",
            detail: DescribeAiError(ex, "The trip plan could not be created. Check the service configuration and try again."),
            statusCode: GetAiErrorStatus(ex));
    }
}).DisableAntiforgery();

// The first question about a new trip, before there are any documents. It is saved as a trip that files can be added to.
api.MapPost("/travel/chat", async (
    ChatRequest request,
    GenerativeAiService generativeService,
    ITravelRepository repository,
    SettingsStore settings,
    ILogger<Program> logger,
    ClaimsPrincipal user) =>
{
    if (CheckMessage(request.Message) is { } messageError)
        return Results.BadRequest(new { error = messageError });

    try
    {
        var question = new ChatTurn { Role = "user", Content = request.Message };
        var plan = new TravelPlan
        {
            UserId = GetUserId(user),
            Title = CreateTitle(request.Message),
            ChatHistory = [question],
        };
        var space = await repository.CheckSpaceAsync(plan);
        if (space != StorageResult.Allowed)
            return NotSaved(space, settings.Current);

        var answer = await generativeService.ChatAsync(
            plan, request.Message, [], await repository.GetAllAsync(plan.UserId));
        plan.ChatHistory.Add(answer.ToTurn());

        var saved = await repository.AddAsync(plan);
        return saved == StorageResult.Allowed ? Results.Ok(plan) : NotSaved(saved, settings.Current);
    }
    catch (AiLimitReachedException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status429TooManyRequests);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Chat failed for a new trip");
        return Results.Problem(
            title: "Chat failed",
            detail: DescribeAiError(ex, "The assistant could not respond. Check the service configuration and try again."),
            statusCode: GetAiErrorStatus(ex));
    }
}).DisableAntiforgery();

api.MapPost("/travel/{id}/chat", async (
    string id,
    ChatRequest request,
    GenerativeAiService generativeService,
    ITravelRepository repository,
    SettingsStore settings,
    ILogger<Program> logger,
    ClaimsPrincipal user) =>
{
    if (CheckMessage(request.Message) is { } messageError)
        return Results.BadRequest(new { error = messageError });

    var plan = await repository.GetAsync(GetUserId(user), id);
    if (plan is null)
        return Results.NotFound(new { error = "Trip not found." });

    try
    {
        var history = plan.ChatHistory.TakeLast(MaxChatHistoryTurns).ToList();
        var question = new ChatTurn { Role = "user", Content = request.Message };

        plan.ChatHistory = history.Append(question).ToList();
        var space = await repository.CheckSpaceAsync(plan);
        if (space != StorageResult.Allowed)
            return NotSaved(space, settings.Current);

        var answer = await generativeService.ChatAsync(
            plan, request.Message, history, await repository.GetAllAsync(plan.UserId));

        var saved = await repository.UpdateAsync(plan.UserId, id, current =>
        {
            current.ChatHistory = current.ChatHistory
                .Append(question)
                .Append(answer.ToTurn())
                .TakeLast(MaxChatHistoryTurns)
                .ToList();
            plan = current;
            return current;
        });
        return saved == StorageResult.Allowed
            ? Results.Ok(new { answer = answer.Text, history = plan.ChatHistory })
            : NotSaved(saved, settings.Current);
    }
    catch (AiLimitReachedException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status429TooManyRequests);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Chat failed for trip {TripId}", id);
        return Results.Problem(
            title: "Chat failed",
            detail: DescribeAiError(ex, "The assistant could not respond. Check the service configuration and try again."),
            statusCode: GetAiErrorStatus(ex));
    }
}).DisableAntiforgery();

api.MapPut("/travel/{id}", async (
    string id,
    PlanRequest request,
    GenerativeAiService generativeService,
    ITravelRepository repository,
    SettingsStore settings,
    ILogger<Program> logger,
    ClaimsPrincipal user) =>
{
    if (request.Documents is null || request.Documents.Count == 0)
        return Results.BadRequest(new { error = "No documents provided." });
    if (request.Documents.Any(document => document is null || string.IsNullOrWhiteSpace(document.Text)))
        return Results.BadRequest(new { error = "Each document must contain extracted text." });

    var existing = await repository.GetAsync(GetUserId(user), id);
    if (existing is null)
        return Results.NotFound(new { error = "Trip not found." });

    var documents = request.Documents;
    if (request.AddToExisting)
    {
        // The browser sends the files again when it never got the answer, although they were saved.
        var added = documents
            .Where(document => !existing.Documents.Any(saved =>
                saved.FileName == document.FileName && saved.Text == document.Text))
            .ToList();
        if (added.Count == 0)
            return Results.Ok(existing);
        documents = [.. existing.Documents, .. added];
    }

    try
    {
        var draft = new TravelPlan
        {
            Id = existing.Id,
            UserId = existing.UserId,
            Documents = documents,
            ChatHistory = existing.ChatHistory,
        };
        var space = await repository.CheckSpaceAsync(draft);
        if (space != StorageResult.Allowed)
            return NotSaved(space, settings.Current);

        var plan = await generativeService.BuildPlanAsync(existing.UserId, documents);

        plan.Id = existing.Id;
        plan.UserId = existing.UserId;
        plan.CreatedAt = existing.CreatedAt;

        var isChanged = false;
        var saved = await repository.UpdateAsync(existing.UserId, id, current =>
        {
            isChanged = request.AddToExisting && current.Documents.Count != existing.Documents.Count;
            if (isChanged)
                return current;

            plan.ChatHistory = current.ChatHistory;
            return plan;
        });
        if (isChanged)
            return Results.Conflict(new { error = "Files were added to this trip on another device at the same time. Try again to add yours too." });

        return saved == StorageResult.Allowed ? Results.Ok(plan) : NotSaved(saved, settings.Current);
    }
    catch (AiLimitReachedException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status429TooManyRequests);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Could not rebuild trip plan for {TripId}", id);
        return Results.Problem(
            title: "Could not rebuild the trip plan",
            detail: DescribeAiError(ex, "The trip plan could not be updated. Check the service configuration and try again."),
            statusCode: GetAiErrorStatus(ex));
    }
}).DisableAntiforgery();

api.MapDelete("/travel/{id}/chat", async (string id, ITravelRepository repository, ClaimsPrincipal user) =>
{
    var plan = await repository.GetAsync(GetUserId(user), id);
    if (plan is null)
        return Results.NotFound(new { error = "Trip not found." });

    await repository.UpdateAsync(plan.UserId, id, current =>
    {
        current.ChatHistory = new List<ChatTurn>();
        return current;
    });
    return Results.NoContent();
});

api.MapGet("/travel", async (ITravelRepository repository, ClaimsPrincipal user) =>
{
    var plans = await repository.GetAllAsync(GetUserId(user));
    return Results.Ok(plans);
});

api.MapGet("/travel/{id}", async (string id, ITravelRepository repository, ClaimsPrincipal user) =>
{
    var plan = await repository.GetAsync(GetUserId(user), id);
    return plan is null
        ? Results.NotFound(new { error = "Trip not found." })
        : Results.Ok(plan);
});

api.MapDelete("/travel/{id}", async (string id, ITravelRepository repository, ClaimsPrincipal user) =>
{
    await repository.DeleteAsync(GetUserId(user), id);
    return Results.NoContent();
});

app.Run();

static string? CheckMessage(string? message)
    => string.IsNullOrWhiteSpace(message) ? "Message is empty."
        : message.Length > 4000 ? "Messages must be 4,000 characters or fewer."
        : null;

static string CreateTitle(string message)
{
    const int maxLength = 60;
    var title = message.ReplaceLineEndings(" ").Trim();
    if (title.Length <= maxLength)
        return title;

    var end = char.IsHighSurrogate(title[maxLength - 1]) ? maxLength - 1 : maxLength;
    return title[..end].TrimEnd() + "…";
}

static string GetUserId(ClaimsPrincipal user)
    => user.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new InvalidOperationException("The user has no id.");

// Behind a proxy every connection comes from the proxy, so the visitor's address is in this header.
static string GetClientAddress(HttpContext context)
    => context.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";

static Task SignInAsync(HttpContext context, User user)
    => context.SignInAsync(
        AuthService.CreatePrincipal(user),
        new AuthenticationProperties { IsPersistent = true });

static IResult NotSaved(StorageResult result, AppSettings settings)
    => result switch
    {
        StorageResult.AccountRemoved => Results.Unauthorized(),
        StorageResult.TripRemoved => Results.NotFound(new { error = "Trip not found." }),
        StorageResult.TotalLimitReached => Results.Json(
            new { error = "The app's storage is full, so nothing new can be saved right now. Your saved trips still work." },
            statusCode: StatusCodes.Status507InsufficientStorage),
        _ => Results.Json(
            new
            {
                error = $"Your storage is full ({settings.StorageBytesPerUser / (1024 * 1024)} MB). "
                    + "Delete a trip or remove some documents and try again.",
            },
            statusCode: StatusCodes.Status413PayloadTooLarge),
    };

static int GetAiErrorStatus(Exception ex)
    => ex is ClientResultException { Status: 429 }
        ? StatusCodes.Status503ServiceUnavailable
        : StatusCodes.Status500InternalServerError;

static string DescribeAiError(Exception ex, string fallback) => ex switch
{
    ClientResultException { Status: 429 } limited =>
        "The AI service has reached its usage limit. " + DescribeWait(limited),
    ClientResultException { Status: 413 } =>
        "The AI service's usage limit was reached. Wait a minute and try again.",
    _ => fallback,
};

static string DescribeWait(ClientResultException ex)
{
    string? retryAfter = null;
    ex.GetRawResponse()?.Headers.TryGetValue("retry-after", out retryAfter);
    if (!double.TryParse(retryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 60)
        return "Wait a minute and try again.";

    var minutes = Math.Ceiling(seconds / 60);
    return minutes < 60
        ? $"Try again in about {minutes} minutes."
        : $"Try again in about {Math.Ceiling(minutes / 60)} hour(s).";
}

public class AuthRequest
{
    public string? Email { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Code { get; set; }
}

public class PlanRequest
{
    public List<TravelDocument> Documents { get; set; } = new();
    public bool AddToExisting { get; set; }
}

public class ChatRequest
{
    public string Message { get; set; } = "";
}
