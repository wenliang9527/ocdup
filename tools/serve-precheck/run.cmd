@echo off
REM PR-0 precheck server launcher - keep this window OPEN while testing.
REM ZCode (type: remote) -> http://127.0.0.1:7788/mcp
REM Two tools: ping (sanity) / progress_demo (~3s, 3 progress notifications).
dotnet run --project "%~dp0" --nologo
