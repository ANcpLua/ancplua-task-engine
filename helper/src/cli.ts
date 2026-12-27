import { collectDetailed } from "./collect";

const asJson = process.argv.includes("--json");
const detailed = await collectDetailed();

if (asJson) {
  console.log(JSON.stringify(detailed, null, 2));
  process.exit(detailed.response.status === "ok" ? 0 : 1);
}

const { response, allCandidates, reposChecked } = detailed;
if (response.status === "error") {
  console.error(`ERROR (${response.checkedAt}): ${response.reason}`);
  process.exit(1);
}

console.log(`Checked ${reposChecked.length} configured repos (${response.repoCount} active) at ${response.checkedAt}`);
console.log(`Total candidates: ${allCandidates.length} | Showing top ${response.cards.length}:\n`);

for (const [index, card] of response.cards.entries()) {
  console.log(`${index + 1}. [${card.kind}] ${card.repo}: ${card.title}`);
  console.log(`   ${card.provenance}`);
  console.log(`   ${card.sourceUrl} (${card.observedAt})`);
}

if (response.cards.length === 0) {
  console.log("Nothing open across active repositories.");
}
