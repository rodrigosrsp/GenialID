# Genial Agent - Deploy

## Estrutura

```
deploy/
├── config.toml      ← Configuração (edite a URL do servidor)
├── build.cmd        ← Compilar o projeto
├── install.cmd      ← Instalar em C:\Program Files\GenialID
├── uninstall.cmd    ← Desinstalar
└── bin/             ← Gerado pelo build (exe + dlls)
```

## Uso

```cmd
# 1. Compilar
deploy\build.cmd

# 2. Instalar (como Administrador)
deploy\install.cmd

# 3. Executar
Menu Iniciar > Genial Agent
```

## Destinos

| O quê | Caminho |
|-------|---------|
| Aplicativo | `C:\Program Files\GenialID\` |
| Configuração | `C:\ProgramData\GenialAgent\config.toml` |
| Dados (IDs, tokens) | `C:\ProgramData\GenialAgent\*.txt` |

## Editar config após instalar

```cmd
notepad "C:\ProgramData\GenialAgent\config.toml"
```

Reinicie o app após editar.
