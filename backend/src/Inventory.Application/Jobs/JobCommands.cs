using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed class JobCommands(IBusinessOperations operations, IJobStore store, IStockWriter stock, IStockReader stockRead,
    StaffAuthorization authorization)
{
    public const string Create = "CreateJobDraft";
    public const string SetRequirement = "SetDraftJobRequirement";
    public const string Target = "job";

    public static BusinessAction CreateAction { get; } =
        new(Create, PermissionKeys.JobsCreate, Target, BusinessResponseScope.StandardJob);
    public static BusinessAction SetRequirementAction { get; } =
        new(SetRequirement, PermissionKeys.JobsUpdate, Target, BusinessResponseScope.StandardJob);

    public async Task<BusinessResult<JobView>> CreateAsync(Guid key, CreateJobInput input, CancellationToken ct)
    {
        var access = CreateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));
        if (!Job.TryReference(input.JobCardReference, out var reference))
            return Reject(BusinessFailure.Invalid("jobCardReference", "Enter a nonblank, single-line job reference of up to 128 characters."));
        if (!Job.TryTitle(input.Title, out var title))
            return Reject(BusinessFailure.Invalid("title", "Enter a nonblank, single-line job title of up to 200 characters."));
        if (input.Requirements.Count > Job.MaximumRequirements)
            return Reject(LineLimit("requirements"));

        HashSet<Guid> seen = [];
        var lines = input.Requirements.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.MaterialId == Guid.Empty)
                return Reject(BusinessFailure.Invalid($"requirements[{i}].materialId", "Choose a material."));
            if (!seen.Add(line.MaterialId))
                return Reject(BusinessFailure.Invalid($"requirements[{i}].materialId", "Include each material only once.", "job.duplicateRequirement"));
            if (QuantityError(line.RequiredQuantity, QuantityLimits.MaximumPrecision, $"requirements[{i}].requiredQuantity") is { } failure)
                return Reject(failure);
        }

        var plan = new StockLockPlan(seen);
        if (lines.Length != 0)
        {
            var precisions = await stockRead.PrecisionsAsync(plan.MaterialIds.ToArray(), ct);
            for (var i = 0; i < lines.Length; i++)
                if (precisions.TryGetValue(lines[i].MaterialId, out var precision)
                    && !QuantityLimits.FitsPrecision(lines[i].RequiredQuantity, precision))
                    return Reject(InvalidPrecision($"requirements[{i}].requiredQuantity"));
        }

        // A BOM is a set. Preserve input order for field errors, but hash equivalent sets identically.
        return await operations.ExecuteAsync(new BusinessOperation(key, Create),
            new { jobCardReference = reference.Display, title, requirements = lines.OrderBy(line => line.MaterialId).ToArray() },
            (transaction, token) => StageCreateAsync(transaction, plan, reference, title, lines, token), ct);
    }

    public async Task<BusinessResult<JobView>> SetRequirementAsync(Guid key, Guid jobId, Guid materialId, SetJobRequirementInput input,
        CancellationToken ct)
    {
        var access = SetRequirementAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));
        if (jobId == Guid.Empty || materialId == Guid.Empty)
            return Reject(BusinessFailure.NotFound);
        if (input.ExpectedJobVersion < 0 || input.ExpectedRequirementVersion is <= 0)
            return Reject(BusinessFailure.Invalid("expectedRequirementVersion", "Use a positive existing requirement version or null to add a material."));
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Reject(BusinessFailure.Invalid("reason", "Enter a revision reason of up to 1000 characters."));
        if (QuantityError(input.RequiredQuantity, QuantityLimits.MaximumPrecision, "requiredQuantity") is { } failure)
            return Reject(failure);

        // Check submitted scale before the shared fingerprint strips trailing zeroes.
        var precisions = await stockRead.PrecisionsAsync([materialId], ct);
        if (precisions.TryGetValue(materialId, out var precision) && !QuantityLimits.FitsPrecision(input.RequiredQuantity, precision))
            return Reject(InvalidPrecision("requiredQuantity"));

        var normalized = input with { Reason = input.Reason.Trim() };
        return await operations.ExecuteAsync(new BusinessOperation(key, SetRequirement, jobId),
            new { materialId, input = normalized },
            (transaction, token) => StageRequirementAsync(transaction, jobId, materialId, normalized, token), ct);
    }

    private async Task<BusinessResult<JobView>> StageCreateAsync(BusinessTransaction transaction, StockLockPlan plan,
        CatalogueText reference, string title, DraftLineInput[] lines, CancellationToken ct)
    {
        var job = new Job(Guid.NewGuid(), reference, title, transaction.Actor.UserId, transaction.RecordedAt);
        List<JobRequirement> identities = [];
        List<JobRequirementView> draft = [];
        if (lines.Length != 0)
        {
            var locked = await stock.LockAsync(plan, ct);
            if (locked.Failure is { } error) return Reject(error);
            var materials = await store.ReadDraftMaterialsAsync(locked.Positions, ct);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (!materials.TryGetValue(line.MaterialId, out var material))
                    return Reject(InactiveMaterial($"requirements[{i}].materialId"));
                if (QuantityError(line.RequiredQuantity, material.QuantityPrecision, $"requirements[{i}].requiredQuantity") is { } failure)
                    return Reject(failure);
                var identity = NewRequirement(job.Id, material);
                identities.Add(identity);
                draft.Add(new JobRequirementView(identity.Id, job.CurrentRequirementRevision, line.RequiredQuantity, material));
            }
        }
        return Stage(transaction, job, reason: null, draft, identities, previous: null, changed: draft, created: true);
    }

    private async Task<BusinessResult<JobView>> StageRequirementAsync(BusinessTransaction transaction, Guid jobId, Guid materialId,
        SetJobRequirementInput input, CancellationToken ct)
    {
        var discovered = await store.DiscoverMaterialsAsync(jobId, ct);
        var plan = new StockLockPlan(discovered.Append(materialId), [jobId]);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } error) return Reject(error);

        var job = locked.Jobs.Single();
        var latestPlan = new StockLockPlan((await store.DiscoverMaterialsAsync(jobId, ct)).Append(materialId), [jobId]);
        if (!plan.Matches(latestPlan)) return BusinessResult<JobView>.ResourcesChanged();
        if (job.Status != JobStatus.Draft)
            return Reject(new BusinessFailure(409, "job.draftRequired", "Only draft requirements can use this operation."));
        if (job.Version != input.ExpectedJobVersion)
            return Reject(BusinessFailure.StaleVersion with { Field = "expectedJobVersion" });

        var current = await store.ReadRevisionAsync(job.Id, job.CurrentRequirementRevision, ct);
        if (current is null) return Reject(BusinessFailure.Unavailable);
        var previous = current.Lines.SingleOrDefault(line => line.Material.MaterialId == materialId);
        if (previous?.Version != input.ExpectedRequirementVersion)
            return Reject(BusinessFailure.StaleVersion with { Field = "expectedRequirementVersion" });
        if (previous is null && current.Lines.Count >= Job.MaximumRequirements)
            return Reject(LineLimit("materialId"));

        var target = locked.Positions.Single(position => position.MaterialId == materialId);
        var materials = await store.ReadDraftMaterialsAsync([target], ct);
        if (!materials.TryGetValue(materialId, out var material))
            return Reject(InactiveMaterial("materialId"));
        if (QuantityError(input.RequiredQuantity, material.QuantityPrecision, "requiredQuantity") is { } failure)
            return Reject(failure);

        job.ReviseDraft(transaction.Actor.UserId, transaction.RecordedAt);
        var created = previous is null ? NewRequirement(job.Id, material) : null;
        var changed = new JobRequirementView(previous?.Id ?? created!.Id, job.CurrentRequirementRevision,
            input.RequiredQuantity, material);
        var draft = current.Lines.Where(line => line.Id != changed.Id).Append(changed).ToArray();
        return Stage(transaction, job, input.Reason, draft, created is null ? [] : [created], previous, [changed], created: false);
    }

    private BusinessResult<JobView> Stage(BusinessTransaction transaction, Job job, string? reason,
        IReadOnlyList<JobRequirementView> draft, IReadOnlyList<JobRequirement> identities, JobRequirementView? previous,
        IReadOnlyList<JobRequirementView> changed, bool created)
    {
        var revision = new JobRequirementRevision(job, transaction.ReceiptId, reason, draft.Count);
        var lines = draft.OrderBy(line => line.Material.MaterialId).ToArray();
        store.Stage(job, revision, identities,
            lines.Select(line => new JobRequirementRevisionLine(revision, line.Id, line.RequiredQuantity, line.Version)), created);

        var audit = new BusinessAudit(Target, job.Id,
            created ? null : new { version = job.Version - 1, revision = revision.Revision - 1, line = previous is null ? null : AuditLine(previous) },
            new { job.Version, revision.Revision, lines = changed.Select(AuditLine).ToArray() }, reason,
            changed.Select(line => new OperationReference("job_requirement", line.Id)).ToArray());
        var view = new JobView(JobSummaryView.From(job, draft.Count), JobRevisionView.From(revision, lines));
        return BusinessResult<JobView>.Change(view, audit, created ? $"/api/v1/jobs/{job.Id}" : null);
    }

    private static JobRequirement NewRequirement(Guid jobId, JobMaterialView material) =>
        new(Guid.NewGuid(), jobId, material.MaterialId, material.BaseUnitId, material.QuantityPrecision);

    private static object AuditLine(JobRequirementView line) => new
    {
        requirementId = line.Id, line.Material.MaterialId, line.Material.BaseUnitId, line.RequiredQuantity, line.Version
    };

    private static BusinessFailure? QuantityError(decimal quantity, short precision, string field) =>
        !JobRequirement.IsPositiveQuantity(quantity)
            ? BusinessFailure.Invalid(field, "Supply a positive quantity. Draft requirement removal is unavailable.", "quantity.invalid")
            : !QuantityLimits.FitsPrecision(quantity, precision) ? InvalidPrecision(field) : null;

    private static BusinessFailure InvalidPrecision(string field) =>
        BusinessFailure.Invalid(field, "Use the material's configured quantity precision.", "quantity.precision");

    private static BusinessFailure InactiveMaterial(string field) =>
        new(409, "job.materialInactive", "Choose an active material with an active category and base unit.", field);

    private static BusinessFailure LineLimit(string field) =>
        BusinessFailure.Invalid(field, $"A draft supports at most {Job.MaximumRequirements} distinct materials.", "job.requirementLimit");

    private static BusinessResult<JobView> Reject(BusinessFailure failure) => BusinessResult<JobView>.Reject(failure);
}
