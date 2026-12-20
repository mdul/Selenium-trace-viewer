# Reporting a security issue

Use [GitHub private vulnerability reporting](https://github.com/mdul/Selenium-trace-viewer/security/advisories/new) for suspected disclosure of sensitive data or unsafe viewer behavior. If private reporting is unavailable, ask the maintainers for a private contact channel without posting details.

Include the package and browser versions, runtime, adapter, tracing options and a reproduction using synthetic inputs. Never send live credentials, cookies or production traces. Public issues are for non-sensitive bugs.

## Handling traces

- Use disposable accounts and limit access and retention for traces, runner attachments, driver logs and temporary work directories.
- Review [redaction limits](README.md#secrets). Screenshots, binary resources, transformed data and logs can still expose private information.
- Only open HTML from trusted sources. Re-exporting an old ZIP updates the viewer and preserves the recorded data.
