import { spawnSync } from "node:child_process"
import { mkdir, mkdtemp, readFile, readdir, rm, writeFile } from "node:fs/promises"
import { tmpdir } from "node:os"
import { basename, dirname, join, resolve } from "node:path"
import { fileURLToPath } from "node:url"
import { createClient } from "@hey-api/openapi-ts"

const flags = process.argv.slice(2)
if (flags.some((flag) => flag !== "--check" && flag !== "--no-build")) {
  throw new Error("Usage: node frontend/scripts/generate-api.mjs [--check] [--no-build]")
}

const root = fileURLToPath(new URL("../../", import.meta.url))
const check = flags.includes("--check")
const project = "backend/tests/Inventory.IntegrationTests/Inventory.IntegrationTests.csproj"
const contract = "docs/architecture/openapi.json"
const generated = "frontend/src/lib/api/generated"
const temporary = resolve(await mkdtemp(join(tmpdir(), "ims-api-contract-")))

function dotnet(args, env = process.env) {
  const result = spawnSync("dotnet", args, { cwd: root, env, stdio: "inherit" })
  if (result.error) throw result.error
  if (result.status !== 0) throw new Error("dotnet " + args[0] + " failed.")
}

async function text(path) {
  try {
    return (await readFile(path, "utf8")).replaceAll("\r\n", "\n")
  } catch (error) {
    if (error.code === "ENOENT") return undefined
    throw error
  }
}

async function fileList(directory, prefix = "") {
  let entries
  try {
    entries = await readdir(directory, { withFileTypes: true })
  } catch (error) {
    if (error.code === "ENOENT") return []
    throw error
  }

  const descendants = await Promise.all(entries.map((entry) => {
    const name = prefix + entry.name
    return entry.isDirectory() ? fileList(join(directory, entry.name), name + "/") : [name]
  }))
  return descendants.flat().sort()
}

try {
  if (!flags.includes("--no-build")) {
    dotnet(["restore", project, "--locked-mode"])
    dotnet(["build", project, "-c", "Release", "--no-restore"])
  }

  const spec = join(temporary, "openapi.json")
  const fixtureSpec = join(temporary, "contract-fixture.json")
  dotnet(["test", project, "-c", "Release", "--no-build", "--filter",
    "FullyQualifiedName=Inventory.IntegrationTests.OpenApiContractTests.PublishesDeterministicContractWithoutDatabase"
    + "|FullyQualifiedName=Inventory.IntegrationTests.OpenApiContractTests.DocumentsTypedScalarsAndExplicitPolicyGroupsOnIsolatedRoutes"],
  { ...process.env, IMS_OPENAPI_EXPORT_FILE: spec, IMS_OPENAPI_FIXTURE_FILE: fixtureSpec })

  const candidate = join(temporary, "generated")
  await createClient({
    input: spec,
    output: { path: candidate },
    plugins: ["@hey-api/typescript", { name: "zod", compatibilityVersion: 4, dates: { offset: true } }],
  })
  await createClient({ input: fixtureSpec, output: join(temporary, "fixture"), plugins: ["@hey-api/typescript"] })
  const fixtureTypes = join(temporary, "fixture-types.ts")
  await writeFile(fixtureTypes, [
    'import type { ContractFixture } from "./fixture/types.gen"',
    "type Assert<T extends true> = T",
    'type QuantityIsString = Assert<ContractFixture["quantity"] extends string ? true : false>',
    'type RevisionIsString = Assert<ContractFixture["expectedVersion"] extends string ? true : false>',
  ].join("\n") + "\n", "utf8")
  const tsc = fileURLToPath(new URL("../node_modules/typescript/bin/tsc", import.meta.url))
  const typecheck = spawnSync(process.execPath, [tsc, "--noEmit", "--strict", "--skipLibCheck",
    "--target", "ES2022", "--module", "ESNext", "--moduleResolution", "Bundler", fixtureTypes], { stdio: "inherit" })
  if (typecheck.error) throw typecheck.error
  if (typecheck.status !== 0) throw new Error("The generated synthetic quantity and revision types did not compile.")

  const outputFiles = await fileList(candidate)
  if (outputFiles.length === 0) throw new Error("The generator produced no TypeScript artifacts.")
  const existingFiles = await fileList(resolve(root, generated))
  const unexpected = existingFiles.filter((name) => !outputFiles.includes(name))
  const outputs = [[contract, spec], ...outputFiles.map((name) => [generated + "/" + name, join(candidate, name)])]
  const missingOrChanged = []

  for (const [destination, source] of outputs) {
    const value = await text(source)
    if (value === undefined) throw new Error("Generated artifact missing: " + destination)
    const old = await text(resolve(root, destination))
    if (value !== old) missingOrChanged.push(destination + (old === undefined ? " (missing)" : " (changed)"))
  }

  if (check) {
    const changes = [...missingOrChanged, ...unexpected.map((name) => generated + "/" + name + " (unexpected)")]
    if (changes.length) {
      throw new Error("API contract drift detected:\n" + changes.join("\n")
        + "\nRun .\\scripts\\generate-api.ps1 (or node frontend/scripts/generate-api.mjs) and commit the artifacts.")
    }
    console.log("OpenAPI and generated TypeScript match the committed artifacts.")
  } else {
    const stale = await Promise.all(unexpected.map(async (name) => {
      const path = resolve(root, generated, name)
      const content = await text(path)
      if (!content?.startsWith("// This file is auto-generated by @hey-api/openapi-ts")) {
        throw new Error("Unexpected file in the generated directory: " + name)
      }
      return path
    }))
    for (const [destination, source] of outputs) {
      const path = resolve(root, destination)
      await mkdir(dirname(path), { recursive: true })
      await writeFile(path, await text(source), "utf8")
    }
    await Promise.all(stale.map((path) => rm(path)))
    console.log("Updated OpenAPI and generated TypeScript.")
  }
} catch (error) {
  console.error(error.message)
  process.exitCode = 1
} finally {
  if (dirname(temporary) === resolve(tmpdir()) && basename(temporary).startsWith("ims-api-contract-")) {
    await rm(temporary, { recursive: true, force: true })
  }
}
