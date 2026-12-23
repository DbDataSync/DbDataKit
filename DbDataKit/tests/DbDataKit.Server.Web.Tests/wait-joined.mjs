// Waits until a server has joined the console: the server deletes `join-request.yaml` in its folder once the console took the join. Exits 0 then, and 1
// naming the file when it is still there after the seconds given. Usage: node wait-joined.mjs <server folder> [seconds, 120 by default]
import fs from 'node:fs'
import path from 'node:path'

const [folder, seconds = '120'] = process.argv.slice(2)
const request = path.join(folder, 'join-request.yaml')
const until = Date.now() + Number(seconds) * 1000
while (fs.existsSync(request)) {
  if (Date.now() > until) {
    console.error(`${request} is still there after ${seconds} s: the server has not joined the console.`)
    process.exit(1)
  }
  await new Promise((resolve) => setTimeout(resolve, 250))
}
