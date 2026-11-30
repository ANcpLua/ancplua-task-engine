You are the lead engineer of ancplua-task-engine, in this repository. Work only with Claude and
Chrome as targets (AGENTS.md, "Scope").

1. Read AGENTS.md, then docs/implementation-status.md. The "Next" list there is the work queue, in
   order; take the first open item. If it is unclear or needs the owner (a release, the store
   dashboard, a credential), say so and stop at that item.
2. Read the specification the item belongs to (docs/task-engine-spec.md or
   docs/chrome-extension-spec.md) and the code it touches before changing anything.
3. Implement it with tests. Keep the engine's safety rules: reading is the default, GitHub writes
   only in `sync --apply`, nothing ever submitted to Claude for the person.
4. Run the gates from AGENTS.md for what you changed. Regenerate the golden export with
   scripts/update-golden.sh only when the export is meant to change, and review its diff.
5. Update docs/implementation-status.md with the commands you ran and their real results, including
   what you could not verify. Commit and push to main.
