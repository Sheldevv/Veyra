use zed_extension_api::{
    self as zed, process::Command, settings::LspSettings, LanguageServerId, Result,
};

const LANGUAGE_SERVER_ID: &str = "veyra-lsp";
const CLI_BINARY: &str = "veyra";
const LSP_ARGUMENT: &str = "lsp";

struct VeyraExtension;

/// Picks the language server command: an explicit `lsp.veyra-lsp.binary` setting wins,
/// otherwise `veyra` from the project shell `$PATH` is used. The default arguments are
/// `["lsp"]`; explicit `arguments` in settings replace them, so include `"lsp"` there.
fn resolve_command(
    configured_binary: Option<String>,
    on_path: Option<String>,
    configured_arguments: Option<Vec<String>>,
) -> Result<(String, Vec<String>)> {
    let command = configured_binary.or(on_path).ok_or_else(|| {
        "veyra was not found on $PATH. Install the Veyra CLI and put its folder on PATH, \
         or set lsp.veyra-lsp.binary.path in Zed settings."
            .to_string()
    })?;
    let args = configured_arguments.unwrap_or_else(|| vec![LSP_ARGUMENT.to_string()]);
    Ok((command, args))
}

impl zed::Extension for VeyraExtension {
    fn new() -> Self {
        VeyraExtension
    }

    fn language_server_command(
        &mut self,
        _language_server_id: &LanguageServerId,
        worktree: &zed::Worktree,
    ) -> Result<Command> {
        let binary = LspSettings::for_worktree(LANGUAGE_SERVER_ID, worktree)
            .ok()
            .and_then(|settings| settings.binary);
        let (configured, arguments) = match binary {
            Some(binary) => (binary.path, binary.arguments),
            None => (None, None),
        };
        let on_path = worktree
            .which(CLI_BINARY)
            .or_else(|| worktree.which("veyra.exe"));
        let (command, args) = resolve_command(configured, on_path, arguments)?;
        Ok(Command {
            command,
            args,
            env: worktree.shell_env(),
        })
    }
}

zed::register_extension!(VeyraExtension);

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn resolves_cli_on_path_with_lsp_argument() {
        let (command, args) =
            resolve_command(None, Some("/usr/local/bin/veyra".to_string()), None).unwrap();
        assert_eq!(command, "/usr/local/bin/veyra");
        assert_eq!(args, vec!["lsp".to_string()]);
    }

    #[test]
    fn configured_binary_overrides_path_lookup() {
        let (command, args) = resolve_command(
            Some("/opt/veyra/veyra".to_string()),
            Some("/usr/local/bin/veyra".to_string()),
            None,
        )
        .unwrap();
        assert_eq!(command, "/opt/veyra/veyra");
        assert_eq!(args, vec!["lsp".to_string()]);
    }

    #[test]
    fn configured_arguments_replace_defaults() {
        let (_, args) = resolve_command(
            None,
            Some("/usr/local/bin/veyra".to_string()),
            Some(vec!["lsp".to_string(), "--project".to_string()]),
        )
        .unwrap();
        assert_eq!(args, vec!["lsp".to_string(), "--project".to_string()]);
    }

    #[test]
    fn missing_cli_names_the_setting() {
        let error = resolve_command(None, None, None).unwrap_err();
        assert!(error.contains("lsp.veyra-lsp.binary.path"));
    }

    #[test]
    fn server_id_matches_manifest() {
        assert_eq!(LANGUAGE_SERVER_ID, "veyra-lsp");
    }
}
