(
    local scriptDir = getFilenamePath (getSourceFileName())
    local dllPath = pathConfig.appendPath scriptDir "..\\bin\\net48\\JK_glTF_Importer.dll"
    dllPath = pathConfig.resolvePathSymbols dllPath

    if doesFileExist dllPath then
    (
        try
        (
            dotNet.loadAssembly dllPath
            local entryClass = dotNetClass "JK_glTF_Importer.PluginEntry"
            if entryClass != undefined then
            (
                entryClass.Register()
                format "[JK glTF 2.0 Importer] Loaded and registered successfully.\n"
            )
        )
        catch
        (
            format "[JK glTF 2.0 Importer] ERROR loading %: %\n" dllPath (getCurrentException())
        )
    )
    else
    (
        format "[JK glTF 2.0 Importer] ERROR: DLL not found at %\n" dllPath
    )

    -- Define MacroScript for File -> Import -> glTF 2.0 (GLB/GLTF)...
    macroScript JK_ImportGLTF
        category:"JK Tools"
        buttonText:"glTF 2.0 (GLB/GLTF)..."
        tooltip:"Import glTF 2.0 (.glb / .gltf) file"
    (
        on execute do
        (
            local f = getOpenFileName caption:"Import glTF 2.0" types:"glTF 2.0 (*.glb;*.gltf)|*.glb;*.gltf|GLB Binary (*.glb)|*.glb|glTF JSON (*.gltf)|*.gltf|All Files (*.*)|*.*"
            if f != undefined then
            (
                local entryClass = dotNetClass "JK_glTF_Importer.PluginEntry"
                if entryClass != undefined then
                (
                    entryClass.RunImport f false
                )
            )
        )
    )

    -- Register into File -> Import menu if menuMan is available (GUI mode)
    try
    (
        local mainMenu = menuMan.getMainMenuBar()
        if mainMenu != undefined then
        (
            local importMenu = menuMan.findMenu "File - Import"
            if importMenu == undefined then
            (
                -- Search under File menu
                for i = 1 to mainMenu.numItems() do
                (
                    local item = mainMenu.getItem i
                    local sub = item.getSubMenu()
                    if sub != undefined and (matchPattern (sub.getTitle()) pattern:"*File*") then
                    (
                        for j = 1 to sub.numItems() do
                        (
                            local subItem = sub.getItem j
                            local sub2 = subItem.getSubMenu()
                            if sub2 != undefined and (matchPattern (sub2.getTitle()) pattern:"*Import*") then
                            (
                                importMenu = sub2
                                exit
                            )
                        )
                    )
                )
            )

            if importMenu != undefined then
            (
                local alreadyAdded = false
                for k = 1 to importMenu.numItems() do
                (
                    local mItem = importMenu.getItem k
                    if (mItem.getTitle()) == "glTF 2.0 (GLB/GLTF)..." then alreadyAdded = true
                )
                if not alreadyAdded then
                (
                    local actionItem = menuMan.createActionItem "JK_ImportGLTF" "JK Tools"
                    if actionItem != undefined then
                    (
                        actionItem.setUseCustomTitle true
                        actionItem.setTitle "glTF 2.0 (GLB/GLTF)..."
                        importMenu.addItem actionItem -1
                        menuMan.updateMenuBar()
                    )
                )
            )
        )
    )
    catch()
)
