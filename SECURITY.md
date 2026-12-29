# Security

Please don't report security problems in public issues. Use **Report a vulnerability** on the
repository's **Security** tab instead.

The parts that matter most are the input hooks (`src/StartHook`), the optional administrator
helper (`src/StartHookHost`), and `install.ps1 -Elevated`, which sets that helper up.
