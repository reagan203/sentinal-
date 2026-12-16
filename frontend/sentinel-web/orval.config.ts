import { defineConfig } from 'orval'

/**
 * Orval code generation for the Sentinel web client (UI-03.1 + UI-03.2).
 *
 * Source of truth: contracts/openapi.yaml (shared contract; never edited here).
 * Run with `npm run api:generate`. Generated output under src/api/generated is committed,
 * so CI type-checks and builds without regenerating.
 *
 * Transport: the Fetch client with a custom mutator (src/api/http.ts). The mutator is the
 * single boundary that handles base URL, bearer auth, JSON/text decoding, RFC 9457 problem
 * details and — new in UI-03.2 — runtime response validation.
 *
 * Runtime validation (UI-03.2): with a custom mutator, Orval does NOT emit inline
 * `.parse()` calls (confirmed in @orval/fetch: `if (hasClientMutator || !validation) return`).
 * Instead, `schemas: { type: 'zod' }` makes each DTO a Zod schema that also exports its
 * inferred TS type, `runtimeValidation` turns validation on, and `includeSchemaInArguments`
 * passes the response's Zod schema to the mutator as `options.schema`. customFetch calls
 * `schema.parse()` once, at that boundary, for every endpoint that has an object/array schema
 * (text endpoints like the Markdown report and the diff receive no schema and pass through).
 */
export default defineConfig({
  // REST Zod schemas (+ inferred models) and TanStack Query hooks, split by OpenAPI tag.
  sentinelApi: {
    input: {
      target: '../../contracts/openapi.yaml',
    },
    output: {
      // One file per tag (auth, incidents, remediations, ...) with co-located hooks.
      mode: 'tags-split',
      target: 'src/api/generated',
      // Each DTO is generated as a Zod schema (`export const Foo = zod.object(...)`) that also
      // exports `type Foo = zod.input<...>` / `FooOutput = zod.output<...>`, so models and
      // their validators live together under generated/model (kept apart from the hand-authored
      // SignalR event schemas in src/realtime).
      schemas: {
        path: 'src/api/generated/model',
        type: 'zod',
      },
      client: 'react-query',
      httpClient: 'fetch',
      // Remove stale generated files on each run; only Orval writes under target.
      clean: true,
      // Prettier is not a project dependency; ESLint ignores the generated folder instead.
      prettier: false,
      // MSW mocks are UI-03.3, not this stage.
      mock: false,
      override: {
        mutator: {
          path: './src/api/http.ts',
          name: 'customFetch',
        },
        // Hand the response's Zod schema to customFetch as options.schema (the explicit
        // validation boundary). Required because a custom mutator suppresses inline validation.
        includeSchemaInArguments: true,
        fetch: {
          // Return the decoded payload directly (not { data, status, headers }); customFetch
          // throws ApiError on non-2xx, so TanStack Query's data is the DTO and its error is an
          // ApiError that preserves status, traceId and field errors.
          includeHttpResponseReturnType: false,
          // Enable runtime validation so schemas are generated and wired through the mutator.
          runtimeValidation: true,
        },
        query: {
          useQuery: true,
          signal: true,
        },
      },
    },
  },
})
