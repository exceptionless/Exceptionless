/**
 * Verifies that every docs page has a title, a short description, a known plan, and `sources` paths that exist.
 *
 * It reads only the repository, so it can run without building the site. CI runs it on every pull request, because
 * moving or deleting a file listed in `sources` breaks a page without changing it.
 */
import { parse } from "lume/deps/yaml.ts"

const repoRoot = ".."
const maxDescriptionLength = 160
const externalSourcePrefixes = ["Exceptionless.Net:", "Exceptionless.JavaScript:"]

const errors: string[] = []

const plans = (JSON.parse(await Deno.readTextFile("_data/plans.json")) as { name: string }[]).map((plan) => plan.name)

await verifyFrontmatter()

if (errors.length) {
  console.error(`Docs frontmatter verification failed with ${errors.length} problem(s):`)
  for (const error of errors) {
    console.error(`- ${error}`)
  }
  Deno.exit(1)
}

console.log("Docs frontmatter verification passed.")

async function verifyFrontmatter(): Promise<void> {
  for await (const path of walk("docs")) {
    if (!path.endsWith(".md")) {
      continue
    }

    const text = await Deno.readTextFile(path)
    const match = text.match(/^---\r?\n([\s\S]*?)\r?\n---/)
    if (!match) {
      errors.push(`${path}: missing frontmatter.`)
      continue
    }

    const data = parse(match[1]) as Record<string, unknown> | null
    if (!data || data.hidden === true || data.draft === true || data.url === false) {
      continue
    }

    if (typeof data.title !== "string" || !data.title.trim()) {
      errors.push(`${path}: missing title.`)
    }

    if (typeof data.description !== "string" || !data.description.trim()) {
      errors.push(`${path}: missing description.`)
    } else if (data.description.length > maxDescriptionLength) {
      errors.push(`${path}: description is ${data.description.length} characters (max ${maxDescriptionLength}).`)
    }

    if (data.plan !== undefined && (typeof data.plan !== "string" || !plans.includes(data.plan))) {
      errors.push(`${path}: plan ${JSON.stringify(data.plan)} is not in _data/plans.json (${plans.join(", ")}).`)
    }

    if (data.sources !== undefined) {
      if (!Array.isArray(data.sources) || data.sources.some((source) => typeof source !== "string")) {
        errors.push(`${path}: sources must be a list of paths.`)
        continue
      }

      for (const source of data.sources as string[]) {
        if (externalSourcePrefixes.some((prefix) => source.startsWith(prefix))) {
          continue
        }

        if (!exists(`${repoRoot}/${source}`)) {
          errors.push(`${path}: source ${source} does not exist in the repository.`)
        }
      }
    }
  }
}

function exists(path: string): boolean {
  try {
    Deno.statSync(path)
    return true
  } catch {
    return false
  }
}

async function* walk(dir: string): AsyncGenerator<string> {
  for await (const entry of Deno.readDir(dir)) {
    const path = `${dir}/${entry.name}`
    if (entry.isDirectory) {
      yield* walk(path)
    } else if (entry.isFile) {
      yield path
    }
  }
}
