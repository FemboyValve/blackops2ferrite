using Ferrite.Managed;

namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    ExternalContentCaptureResult PublishDeferredStaticInput(ExternalContentRequest request,
        ExternalContentCaptureResult captured)
    {
        if (captured.Result.Status != StatusProduced)
            return captured;
        if (sourceOperationGeneration_ == 0 || captured.Records.Count != 1)
            throw new InvalidDataException("Selected static capture has no single source publication owner");
        ExternalContentRecord record = captured.Records[0];
        if (record.Role != RoleNativeProduct || record.Storage != StorageGenerated ||
            record.RepresentationFourCC != FourCC.SJ01 || record.Payload.Length == 0 ||
            record.Identity != request.Identity || record.PathId != request.PathId ||
            record.Representation != request.Representation ||
            record.AssetId != request.AssetId || record.RepresentationSubtype != request.RepresentationSubtype)
            throw new InvalidDataException("Selected static generated input does not match its admitted request");
        ExternalContentDigest digest = new ExternalContentDigestBuilder().Append(record.Payload).Finish();
        if (digest.IsZero)
            throw new InvalidDataException("Selected static generated input has an unavailable publication digest");
        return captured with { Records = [record with {
            SourcePublicationGeneration = sourceOperationGeneration_, SourcePublicationDigest = digest }] };
    }
}
