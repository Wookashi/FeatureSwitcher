using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Extensions;
using Wookashi.FeatureSwitcher.Manager.Api.Models;
using Wookashi.FeatureSwitcher.Manager.Api.Services;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Manager.Api.Controllers;

[ApiController]
[Route("api/nodes")]
[Authorize]
internal class NodesController : ControllerBase
{
    private readonly NodeService _nodeService;
    private readonly NodeAccessService _nodeAccessService;
    private readonly IAuditLogRepository _auditLog;
    private readonly ILogger<NodesController> _logger;

    public NodesController(NodeService nodeService, NodeAccessService nodeAccessService, IAuditLogRepository auditLog, ILogger<NodesController> logger)
    {
        _nodeService = nodeService;
        _nodeAccessService = nodeAccessService;
        _auditLog = auditLog;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult GetAll()
    {
        var allNodes = _nodeService.GetAllNodes();

        var userId = User.GetUserId();
        var isSystemAdmin = User.IsSystemAdmin();

        if (isSystemAdmin)
        {
            var adminResult = allNodes.Select(n => new NodeWithRoleResponse
            {
                Id = n.Id,
                Name = n.Name,
                Address = n.Address,
                Role = "Admin",
            }).ToList();
            return Ok(adminResult);
        }

        var rolesByNodeId = _nodeAccessService.GetAccessibleNodesWithRoles(userId, isSystemAdmin);
        var result = allNodes
            .Where(n => rolesByNodeId.ContainsKey(n.Id))
            .Select(n => new NodeWithRoleResponse
            {
                Id = n.Id,
                Name = n.Name,
                Address = n.Address,
                Role = rolesByNodeId[n.Id],
            })
            .ToList();
        return Ok(result);
    }

    [HttpPut]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult Register([FromBody] NodeRegistrationModel nodeRegistrationModel)
    {
        _nodeService.CreateOrReplaceNode(nodeRegistrationModel);
        return Created();
    }
    
    [HttpDelete("{nodeId:int}")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult Delete(int nodeId)
    {
        _nodeService.DeleteNode(nodeId);
        return Created();
    }

    [HttpGet("{nodeId:int}/applications")]
    public async Task<IActionResult> GetApplications(int nodeId)
    {
        var userId = User.GetUserId();
        var isSystemAdmin = User.IsSystemAdmin();

        if (!_nodeAccessService.CanAccessNode(userId, isSystemAdmin, nodeId))
            return Forbid();

        try
        {
            var apps = await _nodeService.GetApplicationsAsync(nodeId);
            return Ok(apps);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning("Node {NodeId} rejected the Manager's request signature while fetching applications", nodeId);
            return NodeRejectedSignature();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Node {NodeId} unreachable while fetching applications", nodeId);
            return StatusCode(StatusCodes.Status502BadGateway, "Node unreachable");
        }
        catch (OperationCanceledException ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Request to node {NodeId} timed out while fetching applications", nodeId);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out");
        }
    }
    
    
    [HttpGet("{nodeId:int}/state")]
    public async Task<IActionResult> GetNodeState(int nodeId)
    {
        var state = await _nodeService.GetNodeState(nodeId);
        return Ok(state);
    }

    [HttpGet("{nodeId:int}/applications/{appName}/features")]
    public async Task<IActionResult> GetFeatures(int nodeId, string appName)
    {
        var userId = User.GetUserId();
        var isSystemAdmin = User.IsSystemAdmin();
        if (!_nodeAccessService.CanAccessNode(userId, isSystemAdmin, nodeId))
            return Forbid();

        try
        {
            var features = await _nodeService.GetFeaturesForApplicationAsync(nodeId, appName);
            return Ok(features);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning("Node {NodeId} rejected the Manager's request signature while fetching features for app {AppName}", nodeId, appName);
            return NodeRejectedSignature();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Node {NodeId} unreachable while fetching features for app {AppName}", nodeId, appName);
            return StatusCode(StatusCodes.Status502BadGateway, "Node unreachable");
        }
        catch (OperationCanceledException ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Request to node {NodeId} timed out while fetching features for app {AppName}", nodeId, appName);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out");
        }
    }

    [HttpGet("{nodeId:int}/pending-deletion/features")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetPendingFeatures(int nodeId)
    {
        try
        {
            var pending = await _nodeService.GetPendingFeaturesAsync(nodeId);
            return Ok(pending);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning("Node {NodeId} rejected the Manager's request signature while fetching pending features", nodeId);
            return NodeRejectedSignature();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Node {NodeId} unreachable while fetching pending features", nodeId);
            return StatusCode(StatusCodes.Status502BadGateway, "Node unreachable");
        }
        catch (OperationCanceledException ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Request to node {NodeId} timed out while fetching pending features", nodeId);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out");
        }
    }

    [HttpGet("{nodeId:int}/pending-deletion/applications")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetPendingApplications(int nodeId)
    {
        try
        {
            var pending = await _nodeService.GetPendingApplicationsAsync(nodeId);
            return Ok(pending);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning("Node {NodeId} rejected the Manager's request signature while fetching pending applications", nodeId);
            return NodeRejectedSignature();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Node {NodeId} unreachable while fetching pending applications", nodeId);
            return StatusCode(StatusCodes.Status502BadGateway, "Node unreachable");
        }
        catch (OperationCanceledException ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Request to node {NodeId} timed out while fetching pending applications", nodeId);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out");
        }
    }

    /// <summary>
    /// Features the node hides because their application registered without them (ADR 0011). For an older
    /// node, <c>supported</c> is false and the list is empty.
    /// </summary>
    [HttpGet("{nodeId:int}/not-in-code/features")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetNotInCodeFeatures(int nodeId)
    {
        try
        {
            var features = await _nodeService.GetNotInCodeFeaturesAsync(nodeId);
            return Ok(new { supported = features is not null, features = features ?? [] });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning("Node {NodeId} rejected the Manager's request signature while fetching features not in code", nodeId);
            return NodeRejectedSignature();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Node {NodeId} unreachable while fetching features not in code", nodeId);
            return StatusCode(StatusCodes.Status502BadGateway, "Node unreachable");
        }
        catch (OperationCanceledException ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Request to node {NodeId} timed out while fetching features not in code", nodeId);
            return StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out");
        }
    }

    [HttpDelete("{nodeId:int}/applications/{appName}/features/{featureName}/pending")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteFeaturePermanently(int nodeId, string appName, string featureName)
    {
        var username = User.GetUserName();

        var response = await _nodeService.DeleteFeaturePermanentlyAsync(nodeId, appName, featureName);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var body = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<DeletionResultDto>(body, JsonOptions);
            _auditLog.AddEntry(username, "FeaturePermanentlyDeleted",
                $"{featureName} link removed from {appName} on node {nodeId}. Global features deleted: {result?.DeletedFeatures ?? 0}. Removed links: {result?.RemovedApplicationFeatureLinks ?? 0}. Last used: {result?.LastUsedAt:o}. Pending since: {result?.PendingDeletionSince:o}");
            return Ok(result);
        }

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Conflict => Conflict("Feature was restored between view and confirmation"),
            HttpStatusCode.Unauthorized => NodeRejectedSignature(),
            HttpStatusCode.BadGateway => StatusCode(StatusCodes.Status502BadGateway, "Node unreachable"),
            HttpStatusCode.GatewayTimeout => StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out"),
            _ => StatusCode(StatusCodes.Status500InternalServerError)
        };
    }

    [HttpDelete("{nodeId:int}/applications/{appName}/pending")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteApplicationPermanently(int nodeId, string appName)
    {
        var username = User.GetUserName();

        var response = await _nodeService.DeleteApplicationPermanentlyAsync(nodeId, appName);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var body = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<DeletionResultDto>(body, JsonOptions);
            _auditLog.AddEntry(username, "ApplicationPermanentlyDeleted",
                $"{appName} removed from node {nodeId}. Removed feature links: {result?.RemovedApplicationFeatureLinks ?? 0}. Global features deleted: {result?.DeletedFeatures ?? 0}. Last used: {result?.LastUsedAt:o}. Pending since: {result?.PendingDeletionSince:o}");
            return Ok(result);
        }

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => NotFound(),
            HttpStatusCode.Conflict => Conflict("Application was restored between view and confirmation"),
            HttpStatusCode.Unauthorized => NodeRejectedSignature(),
            HttpStatusCode.BadGateway => StatusCode(StatusCodes.Status502BadGateway, "Node unreachable"),
            HttpStatusCode.GatewayTimeout => StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out"),
            _ => StatusCode(StatusCodes.Status500InternalServerError)
        };
    }

    // A 401 from a node means it did not accept the Manager's request signature (the user's own
    // session is fine), so it is reported as a node-side problem, not as "log in again".
    internal const string NodeRejectedSignatureCode = "NodeRejectedSignature";
    internal const string NodeRejectedSignatureMessage =
        "Node rejected the Manager's request signature. Check the node log; it fetches the Manager's keys by itself.";

    private ObjectResult NodeRejectedSignature() =>
        StatusCode(StatusCodes.Status502BadGateway, new { error = NodeRejectedSignatureMessage, code = NodeRejectedSignatureCode });

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    [HttpPut("{nodeId:int}/applications/{appName}/features/{featureName}")]
    public async Task<IActionResult> SetFeatureState(int nodeId, string appName, string featureName,
        [FromBody] FeatureStateModel featureState)
    {
        var userId = User.GetUserId();
        var username = User.GetUserName();
        var isSystemAdmin = User.IsSystemAdmin();

        if (!_nodeAccessService.CanEditNode(userId, isSystemAdmin, nodeId))
            return Forbid();

        featureState.ChangedBy = username;

        var response = await _nodeService.SetFeatureStateAsync(nodeId, appName, featureName, featureState);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var body = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<FeatureUpdateResultDto>(body, JsonOptions);
            var scope = result?.IsShared == true
                ? $"shared flag; affected active applications: {result.AffectedApplications} ({string.Join(", ", result.AffectedApplicationNames)})"
                : "single-application flag";

            _auditLog.AddEntry(username, "ToggleFeature",
                $"{featureName} on node {nodeId} set to {featureState.State} via {appName} ({scope})");
        }
        else
        {
            _logger.LogWarning("Setting feature {FeatureName} in app {AppName} on node {NodeId} failed with status {StatusCode}",
                featureName, appName, nodeId, (int)response.StatusCode);
        }

        return response.StatusCode switch
        {
            HttpStatusCode.OK => Ok(),
            HttpStatusCode.BadRequest => BadRequest(),
            HttpStatusCode.NotFound => NotFound(
                $"Feature '{featureName}' is not registered for application '{appName}' on this node. Refresh the view."),
            // ADR 0011: the application registered without the feature, so its state is fixed.
            HttpStatusCode.Conflict => Conflict(
                $"Feature '{featureName}' is no longer in the code of application '{appName}', so its state cannot be changed. Refresh the view; it is listed on the Cleanup page."),
            HttpStatusCode.Unauthorized => NodeRejectedSignature(),
            HttpStatusCode.BadGateway => StatusCode(StatusCodes.Status502BadGateway, "Node unreachable"),
            HttpStatusCode.GatewayTimeout => StatusCode(StatusCodes.Status504GatewayTimeout, "Node request timed out"),
            _ => StatusCode(StatusCodes.Status500InternalServerError)
        };
    }
}
