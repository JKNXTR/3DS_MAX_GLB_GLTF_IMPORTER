(
    local logFile = createFile @"y:\_AI_TOOLS\JK_Glb_3DS_MAX\tests\batch_log.txt"
    try (
        local entryClass = dotNetClass "JK_glTF_Importer.PluginEntry"
        format "Step 1: entryClass = %\n" entryClass to:logFile
        local res = entryClass.RunImport @"y:\_AI_TOOLS\JK_Glb_3DS_MAX\tests\test_tri.glb" true
        format "VERIFY_RUN_IMPORT_RESULT: %\n" res to:logFile

        local n = getNodeByName "TestTriangle"
        format "VERIFY_NODE_EXISTS: %\n" (n != undefined) to:logFile
        if n != undefined then (
            format "VERIFY_VERTS: % FACES: % MTL: %\n" n.mesh.numverts n.mesh.numfaces n.material to:logFile
            format "VERIFY_POS_0: % POS_30: %\n" (at time 0 n.pos) (at time 30 n.pos) to:logFile
        )
    ) catch (
        format "EXCEPTION: %\n" (getCurrentException()) to:logFile
    )
    close logFile
)
