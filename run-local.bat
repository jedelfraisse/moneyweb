@echo off
rem Runs the MoneyWeb site locally with dotnet watch: code changes are picked up while it runs.
rem Site: https://localhost:7279
rem  - Most changes (pages, wording, logic) apply in place: refresh the browser (Ctrl+R) to see them.
rem  - Changes that can't apply in place (new database migrations, startup or service changes) rebuild and
rem    restart the site on their own; wait for "Application started" in this window, then refresh.
rem New database migrations are applied to your local database when the site starts.
rem Press Ctrl+C in this window to stop.

cd /d "%~dp0"
set DOTNET_WATCH_RESTART_ON_RUDE_EDIT=1
dotnet watch --project MoneyWeb.Blazor --launch-profile https
pause
