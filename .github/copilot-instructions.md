# Copilot Instructions

## Project Guidelines
- When asking the user to run terminal commands, append `2>&1 | clip` so the output is copied to the clipboard, because the user can't manually copy terminal output. Ask for one command at a time.
- Save markdown files the user asks to create (step notes, hand-offs) in the repo-root 'steps' folder.
- After editing non-Markdown files (e.g., .bicep, .json, .yml), verify the file size or a key line on disk. If the change is missing, write the file directly to disk from the terminal (for multi-line content, create a temp .txt file and splice it in), then delete the temp file.
- For Bicep files and any deployment code, the goal is to run this solution in Azure. Delete only what is contradictory or made dead by our own changes. If something looks unused but might be needed later for the Azure deployment, leave it and flag it instead of deleting it.

## Decision-Making Guidelines
- Make small design decisions autonomously and go with the recommended option; only ask the user if a choice would break a hard rule in the master plan (e.g., breaks the local Docker profile or causes significant Azure cost).
- Keep communication minimal to save context.
- Don't run long-running scripts (e.g., local\start-local.ps1) or read their background terminal output yourself; ask the user to run them and report any problems, to save context tokens.
