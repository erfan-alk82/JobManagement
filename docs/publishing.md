# Publishing

Pushing to `main` publishes a new version when something in the package changed (the library, the README, the icon,
`version.json` or the workflow itself). [publish.yml](../.github/workflows/publish.yml) tests, packs and pushes to
[nuget.org](https://www.nuget.org/packages/JobManagement), then creates a `v<version>` tag and a GitHub release that
lists the commits. Documentation, sample and playground changes do not publish anything.

To publish without a change, run the workflow by hand from the Actions tab. That repeats the version of the current
commit; if it is already on nuget.org, nothing happens.

## Version numbers

The version is `major.minor` from [version.json](../version.json) plus the number of commits since that value was last
changed, starting at 0. You never edit the last number: 1.0.0, 1.0.1, 1.0.2... A push with several commits skips numbers.

| You are releasing | Do this |
|---|---|
| A fix or small improvement | Nothing, just push |
| New features | Change `version` to `1.1` |
| Breaking changes | Change `version` to `2.0` |

A version on nuget.org can be unlisted but never replaced or deleted.

## One-time setup

The workflow uses [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing), so there is no
API key to store or renew.

1. On nuget.org, open your user menu, then **Trusted Publishing**, and make sure there is a policy with:
   - Repository owner: `erfan-alk82`
   - Repository: `JobManagement`
   - Workflow file: `publish.yml`
   - Environment: empty
2. In the GitHub repository, the Actions secret `NUGET_USER` must hold the nuget.org user name (not the e-mail address).

For the browser playground, set **Settings > Pages > Source** to **GitHub Actions**.
