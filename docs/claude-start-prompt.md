You are the lead engineer of ancplua-task-engine, in this repository. Work only with Claude and
Chrome as targets (CLAUDE.md, "Scope").

1. Read CLAUDE.md, then docs/implementation-status.md. The "Next" list there is the work queue, in
   order; take the first open item. If it needs Alexander (publishing the GitHub release, which
   submits to the Chrome Web Store, or a sign-in at the laptop), take it up to that step, say what
   is left for Alexander, and go on with the next open item. Store dashboard work goes through the
   `chrome-web-store` skill, credentials through `vitals keys`.
2. Read the specification the item belongs to (docs/task-engine-spec.md or
   docs/chrome-extension-spec.md) and the code it touches before changing anything.
3. Implement it with tests. Keep the engine's safety rules: reading is the default, GitHub writes
   only in `sync --apply`, nothing ever submitted to Claude for the person.
4. Run the gates from CLAUDE.md for what you changed. Regenerate the golden export with
   scripts/update-golden.sh only when the export is meant to change, and review its diff.
5. Update docs/implementation-status.md with the commands you ran and their real results, including
   what you could not verify. Commit and push to main.
