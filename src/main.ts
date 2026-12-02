import { ControlApp, DEFAULT_OPTIONS, lanAddresses, type AppOptions } from './app.js';

const HELP = `Lighting Control engine

Usage: npm start -- [options]

  --port N              Web app port (default 8080)
  --protocol sacn|artnet  Output protocol (default sacn)
  --target IP           Send to one address (sACN unicast or Art-Net node)
  --dry-run             Run everything but send nothing to the network
  --load N              Fill N extra universes with test pixels (up to 1022)
  --fps N               Output frame rate (default 44)
  --help                Show this help
`;

function parseArgs(argv: string[]): AppOptions {
  const o: AppOptions = { ...DEFAULT_OPTIONS };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const next = () => {
      const v = argv[++i];
      if (v === undefined) throw new Error(`Missing value for ${arg}`);
      return v;
    };
    switch (arg) {
      case '--port': o.port = Number(next()); break;
      case '--protocol': {
        const p = next();
        if (p !== 'sacn' && p !== 'artnet') throw new Error('--protocol must be sacn or artnet');
        o.protocol = p;
        break;
      }
      case '--target': o.target = next(); break;
      case '--dry-run': o.dryRun = true; break;
      case '--load': o.loadUniverses = Math.max(0, Math.floor(Number(next()))); break;
      case '--fps': o.fps = Number(next()); break;
      case '--help': case '-h': console.log(HELP); process.exit(0);
      default: throw new Error(`Unknown option ${arg}\n\n${HELP}`);
    }
  }
  return o;
}

async function main(): Promise<void> {
  const options = parseArgs(process.argv.slice(2));
  const app = new ControlApp(options);
  const port = await app.start();
  const s = app.state().stats;
  console.log(`Lighting Control is running.`);
  console.log(`  Output:    ${s.output}`);
  console.log(`  Rig:       ${s.fixtures} fixtures in ${s.universesInUse} universes (engine sized for ${s.universeCount})`);
  console.log(`  This computer:   http://localhost:${port}`);
  for (const ip of lanAddresses()) console.log(`  Phone or tablet: http://${ip}:${port}`);
  console.log(`Press Ctrl+C to stop.`);
  const shutdown = () => {
    app.stop().finally(() => process.exit(0));
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);
}

main().catch((e: Error) => {
  console.error(e.message);
  process.exit(1);
});
