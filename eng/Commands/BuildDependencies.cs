namespace Astra.Build;

internal static class BuildDependencies
{
    internal const string Description = "Locate the build-only MEF reference in the release feed or the NuGet cache.";

    internal static readonly Value NAME = "system.composition.attributedmodel.11.0.0.nupkg";
    internal static readonly Value DIGEST = "15f51620f0f4d5de543d117fb8d57943494102594ca71679a736f38eb82bddb6";

    internal static Value CompositionPackage()
    {
        Value cache = FilePath(Variables().Get("NUGET_PACKAGES", Home / ".nuget/packages"));
        foreach (var folder in Seq(Root / "packages", cache / "system.composition.attributedmodel/11.0.0"))
        {
            Value candidate = folder / NAME;
            if (candidate.IsFile())
            {
                if (Hash(candidate.ReadBytes()) != DIGEST)
                {
                    throw Failure($"Unexpected SHA-256 for {candidate}");
                }
                return candidate.Resolve();
            }
        }
        throw Failure($"Restore the solution first or place {NAME} in {Root / "packages"}");
    }
}
