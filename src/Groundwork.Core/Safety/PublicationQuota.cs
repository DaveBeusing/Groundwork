namespace Groundwork.Core;

/// <summary>Optional fixed publication storage reservation; default disables value publication.</summary>
public readonly record struct PublicationQuota(
    int Participants, int MaximumPayloadBytes, int CandidateBatches, long BackingBytes);
