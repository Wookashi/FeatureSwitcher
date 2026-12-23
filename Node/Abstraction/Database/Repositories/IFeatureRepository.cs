using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

namespace Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;

public interface IFeatureRepository
{
    // ---- Read paths (Active only by default) ----

    public List<ApplicationDto> GetApplications();
    public List<FeatureDto> GetFeaturesForApplication(ApplicationDto application);

    /// <summary>
    /// Same as <see cref="GetFeaturesForApplication"/> but each feature carries usage metadata
    /// (LastUsedAt and the number of state reads by this application in the last 7 days) and the
    /// registered details. Used by the Manager UI.
    /// </summary>
    public List<FeatureWithUsageDto> GetFeaturesWithUsageForApplication(ApplicationDto application);

    public bool GetFeatureState(ApplicationDto application, string featureName);

    /// <summary>
    /// States of the named features of the application, for the client's background synchronization
    /// (ADR 0009). Active and NotInCode links to Active features; names that don't match are left out. It is
    /// not a use of the features, so it neither records usage nor restores anything pending deletion. The
    /// application naming a feature shows that it is in its code, so NotInCode links among them become
    /// Active again (ADR 0011); that is the only write, and only when there is such a link.
    /// </summary>
    public FeatureStatesDto GetFeatureStates(ApplicationDto application, IReadOnlyCollection<string> featureNames);

    // ---- Mutations ----

    /// <summary>
    /// Append-only: adds features that don't exist, restores any in PendingDeletion or NotInCode that
    /// are in the payload (features missing from it are hidden separately, by
    /// <see cref="MarkFeaturesNotInCode"/>). Existing Active features are left as-is. Bumps application LastUsedAt and
    /// restores the application if it was PendingDeletion. Replaces the stored details of every
    /// registered link with <see cref="FeatureDto.Details"/> (expected to be sanitized already);
    /// <c>null</c> clears them.
    /// </summary>
    public void RegisterApplication(ApplicationDto application, List<FeatureDto> features);

    /// <summary>
    /// Marks the application's Active links to features not in <paramref name="featureNamesInCode"/> as
    /// NotInCode (ADR 0011), after a registration that did not name them. Nothing is deleted and flag
    /// states are not changed. Returns the names of the features marked.
    /// </summary>
    public IReadOnlyList<string> MarkFeaturesNotInCode(ApplicationDto application, IReadOnlyCollection<string> featureNamesInCode);

    /// <summary>
    /// Makes every NotInCode link Active again, used at startup when hiding features missing from a
    /// registration is turned off. Returns the number of links restored.
    /// </summary>
    public int RestoreAllNotInCode();

    public FeatureUpdateResultDto UpdateFeature(ApplicationDto application, FeatureDto featureDto);

    /// <summary>
    /// Records a single state read for the given (app, feature) pair on today's UTC date. If the link is
    /// NotInCode, or the link, feature or application is PendingDeletion, it is restored immediately. The use itself
    /// (LastUsedAt and the application's daily read count) is buffered in memory and written by
    /// <see cref="FlushFeatureUsage"/>, so recording a use does not write to the database.
    /// Registrations update LastUsedAt but are not counted as reads.
    /// </summary>
    public void RecordFeatureUsage(ApplicationDto application, string featureName);

    /// <summary>
    /// Writes all buffered usage (from <see cref="RecordFeatureUsage"/> and registrations) in a single
    /// transaction. On failure the usage stays buffered for the next flush and the exception is
    /// rethrown. Returns the number of buffered entries written.
    /// </summary>
    public int FlushFeatureUsage();

    // ---- Sweep ----

    /// <summary>
    /// Marks every Active or NotInCode application-feature link whose LastUsedAt is older than the threshold as PendingDeletion.
    /// Returns the number transitioned.
    /// </summary>
    public int MarkStaleApplicationFeaturesPending(DateTime threshold);

    /// <summary>
    /// Marks every Active application as PendingDeletion when (a) it has no Active features and
    /// (b) its LastUsedAt is older than the threshold. Returns the number transitioned.
    /// </summary>
    public int MarkStaleApplicationsPending(DateTime threshold);

    /// <summary>
    /// Deletes daily read counts for days before the UTC day of <paramref name="thresholdUtc"/>, in
    /// batches. Returns the number of rows deleted.
    /// </summary>
    public int DeleteUsageOlderThan(DateTime thresholdUtc);

    // ---- Pending-delete queries ----

    public List<PendingFeatureDto> GetPendingFeatures();
    public List<PendingApplicationDto> GetPendingApplications();

    /// <summary>Links hidden as no longer in the application's code (ADR 0011).</summary>
    public List<NotInCodeFeatureDto> GetNotInCodeFeatures();

    // ---- Permanent deletion (race-protected) ----

    /// <summary>
    /// Permanently removes an application-feature link. The global feature is removed only when
    /// no other application references it. Throws
    /// <see cref="Wookashi.FeatureSwitcher.Node.Abstraction.Infrastructure.Exceptions.FeatureNotPendingDeletionException"/>
    /// if the feature is not currently in PendingDeletion state (it was restored by a recent use).
    /// </summary>
    public DeletionResultDto PermanentlyDeleteFeature(string applicationName, string featureName);

    /// <summary>
    /// Permanently removes an application and its application-feature links. Global features are
    /// removed only when no other application references them. Same race-protection behavior as
    /// <see cref="PermanentlyDeleteFeature"/>.
    /// </summary>
    public DeletionResultDto PermanentlyDeleteApplication(string applicationName);
}
