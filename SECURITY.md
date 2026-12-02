# Security policy

## Reporting a vulnerability

Please report vulnerabilities **privately**, not in a public issue: open the repository's **Security** tab and choose **Report a vulnerability** ([direct link](https://github.com/anSofts/ContainerManager/security/advisories/new)).

Include the app and version, the engine, the steps to reproduce and the impact you see. You will get an answer as soon as possible; fixes are released for the latest version of each platform.

## Scope

ContainerManager drives the engines' own CLIs and never runs a background service. Particularly relevant are issues where the app could:

- put a secret on a command line, in a log or in a world-readable file;
- run a command through a shell or with arguments taken from untrusted input;
- change a container, context or cluster without the user's confirmation;
- lose data during the Docker editor's re-creation or a backup restore.

Vulnerabilities in Docker, Podman, Apple Container or Kubernetes themselves should be reported to those projects.
