@echo off
setlocal
set "CLAUDE_CONFIG_DIR=%USERPROFILE%\.claude"
for %%v in (ANTHROPIC_AUTH_TOKEN ANTHROPIC_API_KEY ANTHROPIC_BASE_URL ANTHROPIC_CUSTOM_HEADERS ANTHROPIC_PROFILE CLAUDE_CODE_OAUTH_TOKEN CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR CLAUDE_CODE_USE_BEDROCK CLAUDE_CODE_USE_VERTEX CLAUDE_CODE_USE_FOUNDRY CLAUDE_CODE_USE_MANTLE) do set "%%v="
set "HTTP_PROXY=http://127.0.0.1:28485"
set "HTTPS_PROXY=%HTTP_PROXY%"
set "ALL_PROXY=%HTTP_PROXY%"
set "NO_PROXY=localhost,127.0.0.1,::1"
set "DISABLE_AUTOUPDATER=1"
set "BROWSER=%~dp0LoginBrowser.exe"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Check-PersonalEntry.ps1"
if errorlevel 1 exit /b 1
"C:\Xiangdong\ClaudeLanding\claude.exe" --setting-sources user %*
exit /b %errorlevel%
