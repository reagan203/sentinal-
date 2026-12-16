/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Base URL for the Sentinel REST API, e.g. http://localhost:8080/api/v1 (see contracts/openapi.yaml). */
  readonly VITE_API_BASE_URL?: string
  /**
   * Overrides the SignalR incident hub URL (UI-17). By default it is derived from VITE_API_BASE_URL
   * (http://localhost:8080/api/v1 gives http://localhost:8080/hubs/incidents). "off" turns live
   * updates off, and the screens poll the REST API.
   */
  readonly VITE_HUB_URL?: string
  /** Set to "true" in development to start the MSW mock worker (UI-03.3A). */
  readonly VITE_ENABLE_MSW?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
