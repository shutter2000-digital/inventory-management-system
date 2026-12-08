using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Api.Jobs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CompleteJobRequest(
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired] RevisionString ExpectedApprovedRevision,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewToken,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired] bool InstallationConfirmed,
    [property: JsonRequired] bool CustomerHandoverConfirmed,
    [property: JsonRequired] bool MaterialReconciliationConfirmed,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string SupervisorConfirmation,
    [property: StringLength(JobClosureCommands.HandoverReferenceLength)] string? ExternalHandoverReference = null)
{
    internal CloseJobInput ToInput() => new(ExpectedJobVersion.Value, ExpectedApprovedRevision.Value, ReviewToken, Reason,
        new JobHandoverConfirmation(InstallationConfirmed, CustomerHandoverConfirmed, MaterialReconciliationConfirmed,
            SupervisorConfirmation, ExternalHandoverReference));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CancelJobRequest(
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewToken,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    RevisionString? ExpectedApprovedRevision = null)
{
    internal CloseJobInput ToInput() => new(ExpectedJobVersion.Value, ExpectedApprovedRevision?.Value, ReviewToken, Reason);
}

internal sealed record ClosureMaterialDto(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString? OriginalApprovedQuantity,
    [property: JsonRequired] DecimalString? ApprovedQuantity,
    [property: JsonRequired, RegularExpression(ClosureMaterialDto.TotalPattern)] string GrossIssued,
    [property: JsonRequired, RegularExpression(ClosureMaterialDto.TotalPattern)] string ReusableReturned,
    [property: JsonRequired] DecimalString EffectiveNetIssued,
    [property: JsonRequired] DecimalString OutstandingReserved)
{
    // Lifetime issues and returns may each exceed the stock limit through repeated issue/return cycles.
    internal const string TotalPattern = "^(0|[1-9][0-9]{0,28})([.][0-9]{1,6})?$";

    internal static ClosureMaterialDto From(ClosureMaterialView row) =>
        new(row.RequirementId, row.MaterialId, row.BaseUnitId, row.UnitSymbol, row.QuantityPrecision,
            Quantity(row.OriginalApprovedQuantity), Quantity(row.ApprovedQuantity), Total(row.GrossIssued),
            Total(row.ReusableReturned), new DecimalString(row.EffectiveNetIssued), new DecimalString(row.OutstandingReserved));

    internal static string Total(decimal quantity) => quantity.ToString(CultureInfo.InvariantCulture);
    internal static DecimalString? Quantity(decimal? quantity) => quantity is decimal value ? new DecimalString(value) : null;
    internal static RevisionString? Revision(long? revision) => revision is long value ? new RevisionString(value) : null;
}

internal sealed record JobHandoverConfirmationDto(
    [property: JsonRequired] bool InstallationConfirmed,
    [property: JsonRequired] bool CustomerHandoverConfirmed,
    [property: JsonRequired] bool MaterialReconciliationConfirmed,
    [property: JsonRequired] string SupervisorConfirmation,
    [property: JsonRequired] string? ExternalHandoverReference);

internal sealed record JobClosureEvidenceDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] string PreviousStatus,
    [property: JsonRequired] string Status,
    [property: JsonRequired] RevisionString PreviousJobVersion,
    [property: JsonRequired] RevisionString ResultingJobVersion,
    [property: JsonRequired] RevisionString? ApprovedRevision,
    [property: JsonRequired] Guid ActorId,
    [property: JsonRequired] DateTimeOffset RecordedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] JobHandoverConfirmationDto? Confirmation,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewedStateToken,
    [property: JsonRequired] IReadOnlyList<ClosureMaterialDto> ReviewedMaterials)
{
    internal static JobClosureEvidenceDto From(JobClosureEvidenceView row) =>
        new(row.Id, row.JobId, row.PreviousStatus.ToString().ToLowerInvariant(), row.Status.ToString().ToLowerInvariant(),
            new RevisionString(row.PreviousJobVersion), new RevisionString(row.ResultingJobVersion),
            ClosureMaterialDto.Revision(row.ApprovedRevision), row.ActorId, row.RecordedAt, row.EffectiveDate, row.Reason,
            row.Confirmation is { } confirmation ? new JobHandoverConfirmationDto(confirmation.InstallationConfirmed,
                confirmation.CustomerHandoverConfirmed, confirmation.MaterialReconciliationConfirmed,
                confirmation.SupervisorConfirmation, confirmation.ExternalHandoverReference) : null,
            row.ReviewedStateToken, row.ReviewedMaterials.Select(ClosureMaterialDto.From).ToArray());
}

internal sealed record ClosureReleaseDto(
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString ReleasedQuantity,
    [property: JsonRequired] RevisionString ReservationVersion,
    [property: JsonRequired] Guid EventId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventNo)
{
    internal static ClosureReleaseDto From(ClosureReleaseView row) =>
        new(row.ReservationId, row.RequirementId, row.MaterialId, row.BaseUnitId, row.UnitSymbol, row.QuantityPrecision,
            new DecimalString(row.ReleasedQuantity), new RevisionString(row.ReservationVersion), row.EventId, row.EventNo);
}

internal sealed record JobClosureResultDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] JobClosureEvidenceDto Closure,
    [property: JsonRequired] IReadOnlyList<ClosureReleaseDto> ReleasedReservations,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static JobClosureResultDto From(JobClosureResultView row, Guid key, DateTimeOffset committedAt) =>
        new(key, committedAt, JobClosureEvidenceDto.From(row.Closure), row.ReleasedReservations.Select(ClosureReleaseDto.From).ToArray(),
            row.ResultReferences);
}

internal sealed record JobMaterialReadinessDto(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] RevisionString? RequirementVersion,
    [property: JsonRequired] JobMaterialDto Material,
    [property: JsonRequired] DecimalString? OriginalApprovedQuantity,
    [property: JsonRequired] DecimalString? ApprovedQuantity,
    [property: JsonRequired, RegularExpression(ClosureMaterialDto.TotalPattern)] string GrossIssued,
    [property: JsonRequired, RegularExpression(ClosureMaterialDto.TotalPattern)] string ReusableReturned,
    [property: JsonRequired] DecimalString EffectiveNetIssued,
    [property: JsonRequired] DecimalString EffectivePostIssueWaste,
    [property: JsonRequired] DecimalString NonWasteNetIssued,
    [property: JsonRequired] DecimalString OutstandingReserved,
    [property: JsonRequired] DecimalString UnallocatedDemand,
    [property: JsonRequired] DecimalString RemainingIssueDemand,
    [property: JsonRequired] string? Coverage,
    [property: JsonRequired] bool FullyNetIssued,
    [property: JsonRequired] DecimalString? CurrentAvailable,
    [property: JsonRequired] DecimalString? CurrentlyCoverableShortage,
    [property: JsonRequired] RevisionString? StockVersion,
    [property: JsonRequired] RevisionString? StockPhysicalVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DecimalString? EffectiveWasteReplacement = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), RegularExpression(ClosureMaterialDto.TotalPattern)] string? EffectiveOverrun = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), RegularExpression(ClosureMaterialDto.TotalPattern)] string? ExecutedOverrun = null)
{
    internal static JobMaterialReadinessDto From(JobMaterialFacts row, bool actionable)
    {
        var commitment = row.Commitment;
        var approved = row.ApprovedQuantity.HasValue;
        var coverage = approved ? commitment.Coverage switch
        {
            MaterialCoverage.Covered => "covered",
            MaterialCoverage.PartiallyCovered => "partiallyCovered",
            _ => "unallocated"
        } : null;
        var coverable = actionable && approved && row.CurrentAvailable is decimal available
            ? commitment.CoverableShortage(available) : (decimal?)null;

        return new JobMaterialReadinessDto(row.RequirementId, ClosureMaterialDto.Revision(row.RequirementVersion),
            JobMaterialDto.From(row.Material), ClosureMaterialDto.Quantity(row.OriginalApprovedQuantity),
            ClosureMaterialDto.Quantity(row.ApprovedQuantity), ClosureMaterialDto.Total(commitment.GrossIssued),
            ClosureMaterialDto.Total(commitment.ReusableReturned), new DecimalString(commitment.EffectiveNetIssued),
            new DecimalString(commitment.PostIssueWaste), new DecimalString(commitment.NonWasteNetIssued),
            new DecimalString(commitment.OutstandingReserved), new DecimalString(commitment.UnallocatedDemand),
            new DecimalString(commitment.RemainingIssueDemand), coverage, approved && commitment.RemainingIssueDemand == 0,
            ClosureMaterialDto.Quantity(row.CurrentAvailable), ClosureMaterialDto.Quantity(coverable),
            ClosureMaterialDto.Revision(row.StockVersion), ClosureMaterialDto.Revision(row.StockPhysicalVersion),
            row.EffectiveWasteReplacement > 0m ? new DecimalString(row.EffectiveWasteReplacement) : null,
            row.ExecutedOverrun > 0m ? ClosureMaterialDto.Total(row.EffectiveOverrun) : null,
            row.ExecutedOverrun > 0m ? ClosureMaterialDto.Total(row.ExecutedOverrun) : null);
    }
}

internal sealed record JobReadinessDto(
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] string JobCardReference,
    [property: JsonRequired] string Status,
    [property: JsonRequired] RevisionString JobVersion,
    [property: JsonRequired] RevisionString CurrentRequirementRevision,
    [property: JsonRequired] RevisionString? OriginalApprovedRevision,
    [property: JsonRequired] RevisionString? CurrentApprovedRevision,
    [property: JsonRequired] bool HasApprovedRequirements,
    [property: JsonRequired] bool MaterialObligationsActionable,
    [property: JsonRequired] bool CurrentAvailabilityDisclosed,
    [property: JsonRequired] bool PostIssueWasteRecordingSupported,
    [property: JsonRequired] bool ReplacementApprovalSupported,
    [property: JsonRequired] bool ActorCanClose,
    [property: JsonRequired] bool CanComplete,
    [property: JsonRequired] bool CanCancel,
    [property: JsonRequired] string? CompletionBlocker,
    [property: JsonRequired] string? CancellationBlocker,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string? ReviewToken,
    [property: JsonRequired] JobClosureEvidenceDto? Closure,
    [property: JsonRequired] IReadOnlyList<JobMaterialReadinessDto> Requirements,
    [property: JsonRequired] DateTimeOffset AsOf)
{
    internal static JobReadinessDto From(JobReadinessView row)
    {
        var (job, materials, closure, asOf) = row.Snapshot;
        var active = job.Status == JobStatus.Active;
        return new JobReadinessDto(job.Id, job.Reference, job.Status.ToString().ToLowerInvariant(), new RevisionString(job.Version),
            new RevisionString(job.CurrentRequirementRevision), ClosureMaterialDto.Revision(job.OriginalApprovedRevision),
            ClosureMaterialDto.Revision(job.CurrentApprovedRevision), job.CurrentApprovedRevision.HasValue, active,
            row.DiscloseAvailability, active, active, row.ActorCanClose, row.ActorCanClose && row.CompletionBlocker is null,
            row.ActorCanClose && row.CancellationBlocker is null, row.CompletionBlocker, row.CancellationBlocker,
            row.ReviewToken, closure is null ? null : JobClosureEvidenceDto.From(closure),
            materials.Select(material => JobMaterialReadinessDto.From(material, active)).ToArray(), asOf);
    }
}
