/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** The tenant the Entra app registration lives in. */
  readonly VITE_ENTRA_TENANT_ID?: string
  /** The Entra app registration's client id. */
  readonly VITE_ENTRA_CLIENT_ID?: string
  /**
   * Redirect path (or full URL) used as the MSAL redirectUri. Must exactly
   * match a redirect URI registered on the Entra app registration by IT.
   * Optional; defaults to "/" when unset.
   */
  readonly VITE_REDIRECT_URI?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
