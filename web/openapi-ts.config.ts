import { defineConfig } from '@hey-api/openapi-ts'

export default defineConfig({
  input: '../openapi/Skoleoverblikket.Api.json',
  output: { path: 'src/api/generated', importFileExtension: '.ts' },
  plugins: ['@tanstack/react-query'],
})
