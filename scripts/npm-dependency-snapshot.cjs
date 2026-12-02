const fs = require('node:fs')

const [sha, runId, npmVersion] = process.argv.slice(2)
const { components, dependencies, metadata } = JSON.parse(fs.readFileSync(0, 'utf8'))
const packageUrls = new Map(components.map(component => [component['bom-ref'], component.purl]))
const graph = new Map(dependencies.map(({ ref, dependsOn }) => [ref, dependsOn]))
const direct = new Set(graph.get(metadata.component['bom-ref']))
if (!direct.size || packageUrls.size !== components.length || new Set(packageUrls.values()).size !== components.length) {
  throw new Error('Expected a root dependency list and unique package URLs')
}

const resolved = Object.fromEntries(components.map(component => {
  const ref = component['bom-ref']
  const children = (graph.get(ref) ?? []).map(child => packageUrls.get(child))
  if (!component.purl || children.includes(undefined)) throw new Error('Incomplete npm dependency graph')
  const development = component.properties?.some(property =>
    property.name === 'cdx:npm:package:development' && property.value === 'true')
  return [component.purl, {
    package_url: component.purl,
    relationship: direct.has(ref) ? 'direct' : 'indirect',
    scope: development ? 'development' : 'runtime',
    dependencies: children,
  }]
}))

process.stdout.write(JSON.stringify({
  version: 0,
  sha,
  ref: 'refs/heads/main',
  scanned: new Date().toISOString(),
  job: { id: runId, correlator: 'krono-npm-lockfile' },
  detector: { name: 'npm sbom', version: npmVersion, url: 'https://docs.npmjs.com/cli/commands/npm-sbom' },
  manifests: {
    'package-lock.json': {
      name: 'package-lock.json',
      file: { source_location: 'package-lock.json' },
      resolved,
    },
  },
}))
