# Publishing

There are two packages, [JobManagement](https://www.nuget.org/packages/JobManagement) and
[JobManagement.EntityFrameworkCore](https://www.nuget.org/packages/JobManagement.EntityFrameworkCore). They are always
published together with the same version.

Pushing to `main` publishes a new version when something in a package changed (a library, the icon, `version.json`,
`Directory.Build.props` or the workflow itself). [publish.yml](../.github/workflows/publish.yml) tests, packs and pushes to
nuget.org, then creates a `v<version>` tag and a GitHub release that lists the commits. Documentation, sample and
playground changes do not publish anything.

The page on nuget.org is built from the package: its text is the `PACKAGE.md` next to the project file, and the
description and tags are in the project file. Changes there show up with the next version.

To publish without a change, run the workflow by hand from the Actions tab. That repeats the version of the current
commit; if it is already on nuget.org, nothing happens.

## Version numbers

The version is `major.minor` from [version.json](../version.json) plus the number of commits since that value was last
changed, starting at 0. You never edit the last number: 1.0.0, 1.0.1, 1.0.2... A push with several commits skips numbers.

| You are releasing | Do this |
|---|---|
| A fix or small improvement | Nothing, just push |
| New features | Raise the second number of `version`, for example to `1.2` |
| Breaking changes | Change `version` to `2.0` |

After a major release, set `PackageValidationBaselineVersion` in both project files to it. Packing fails when the API
breaks users of that version. `JobManagement.EntityFrameworkCore` has no baseline yet; set it to the first version that
is on nuget.org.

A version on nuget.org can be unlisted but never replaced or deleted.

## Branch protection

Two rulesets protect `main`: nobody can force-push or delete it, and pull requests need green CI. Administrators can
bypass the second one, which keeps direct pushes possible. The rule names the CI jobs, so update it when you rename them.

## One-time setup

The workflow uses [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing), so there is no
API key to store or renew.

1. On nuget.org, open your user menu, then **Trusted Publishing**, and make sure there is a policy with:
   - Repository owner: `erfan-alk82`
   - Repository: `JobManagement`
   - Workflow file: `publish.yml`
   - Environment: empty
   - Scopes: publishing new packages and new versions is allowed, and the package pattern, if there is one, covers both
     packages (for example `JobManagement*`). Check this before the first release of a new package.
2. In the GitHub repository, the Actions secret `NUGET_USER` must hold the nuget.org user name (not the e-mail address).

For the browser playground, set **Settings > Pages > Source** to **GitHub Actions**.
