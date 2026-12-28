// Writes server.js, the file that DeskFerry contains and puts into the Cloudflare account of its user.
import { readFileSync, writeFileSync } from "node:fs";

const built = readFileSync("dist/index.js", "utf8").replace(/\/\/# sourceMappingURL=.*\s*$/, "");
writeFileSync("server.js", `// Built from src by "npm run build". Do not change it by hand.\n${built}`);
