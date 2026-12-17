-- Only the explicit auto-play request may click the in-game skill skip button.
local function try(f,...)
    local ok,v=pcall(f,...)
    if ok then return v end
    return nil
end
local function valid(o) return o~=nil and o:IsValid() end
local function name(o) return o:GetFName():ToString() end
local function class(o) return name(o:GetClass()) end
local function all(k) return FindAllOf(k) or {} end
local function one(k)
    for _,o in ipairs(all(k)) do if valid(o) then return o end end
end
local function visible(o) return valid(o) and o:IsVisible() end
local function focused(o) return o:HasKeyboardFocus() or o:HasFocusedDescendants() end
local function snapshot(skip)
    local data,panels,buttons,cards={},{},{},{}
    local function put(k,v)
        if v~=nil then data[k]=tostring(v):gsub("[%c]+"," "):sub(1,350) end
    end
    local function emit(phase)
        local lines={}
        for k,v in pairs(data) do lines[#lines+1]=k.."="..v end
        table.sort(lines)
        return phase.."\n"..table.concat(lines,"\n")
    end
    local blocked={
        WB_GameMenu_C=true,WB_Setting_C=true,WB_GameMenu_QuitDialogue_C=true,WB_Title_C=true,
        WB_SearchMode_C=true,WB_Ending_C=true,WB_GameOver_C=true,WB_SoulResult_C=true,
        WB_RewardAcceptDialogue_C=true,WB_DifficultySelect_C=true,WB_GameOver_StatusUp_C=true,
        WB_LevelUpOk_C=true,WB_TutorialDialog_C=true,WB_MainGame_StatusCheck_C=true,
        WB_MainGame_HandCheck_C=true,WB_CommonDialogue_ForSearch_C=true,WB_Setting_Confirm_C=true,
        WB_SoulTrickResult_C=true,WB_MainGame_FamTrickHelpDialog_C=true,WB_ChoiseSimple_C=true
    }
    for _,o in ipairs(all("UserWidget")) do
        if visible(o) then
            local c=class(o)
            if o:IsInViewport() then
                if blocked[c] then return "blocked\n"..c end
                panels[c]=o
            end
            if c=="WB_MainGame_SkillCard_C" then cards[name(o)]=o end
            if c:find("^WB_") and focused(o) then buttons[c]=name(o) end
        end
    end
    local s=one("BCS_MainGameSubsystem")
    if not panels.WB_MainGame_C or not s or not valid(s.Player) or not valid(s.Bartender) then
        return "outside\nno battle HUD"
    end
    local function score(who,actor)
        local t=actor.DrinkerStatus
        if not valid(t) then error("no score") end
        put(who..".alcohol",t.AlcoholCurrent)
        put(who..".limit",t.AlcoholMax)
        return t.bBusted
    end
    local lost=score("YOU",s.Player)
    local won=score("FEMME",s.Bartender)
    put("turn",s.CurrentTurn+1)
    if valid(s.CurrentFamSkill) then put("activeRule",name(s.CurrentFamSkill)) end
    if lost or won then put("result",lost and (won and "draw" or "loss") or "win");return emit("result") end
    local movie=panels.WB_MainGame_RunSkill_C
    if movie then
        if skip then
            local owner="."..name(movie).."."
            for _,button in ipairs(all("WB_Common_SkipButton_C")) do
                if visible(button) and button:GetFullName():find(owner,1,true)
                  and button:GetIsEnabled() and button:IsSkipAvailable() and not button:IsSkipPressed() then
                    button:HandleButtonClicked()
                    put("skipped","card")
                    break
                end
            end
        end
        return emit("busy")
    end
    local choice=panels.WB_Choise_C
    local hand=panels.WB_MainGame_BeforeStart_V2_C
    local rule=panels.WB_MainGame_SuggestFamRule_C
    local deal=panels.WB_MainGame_DrinkDeckBonus_C
    local phase="busy"
    if choice then
        if not buttons.WB_Choise_C or (not rule and not deal) then return emit("busy") end
        phase=rule and "rule" or "deal"
        local nav=buttons.WB_UINavButton_NoImage_C
        if nav~="NavButtonLeft" and nav~="NavButtonRight" then return emit("busy") end
        put("focus",nav=="NavButtonLeft" and "left" or "right")
        put("cost.left",choice.UseMoney and choice.UseMoneyCount or 0)
        put("cost.right",choice.UseMoneyRight and choice.UseMoneyCountRight or 0)
        if deal and not rule then
            local amounts={}
            s.DrinkDeck:ForEach(function(_,v)
                local d=v:get()
                if valid(d) then amounts[#amounts+1]=d.Alcohol end
            end)
            table.sort(amounts)
            if #amounts>0 then put("deck",table.concat(amounts,",")) end
        end
    elseif panels.WB_CoinFlip_C then
        if not panels.WB_CoinFlipResult_C then phase="flip" end
    elseif hand and buttons.WB_MainGame_BeforeStart_V2_C then
        phase=hand.bDiscardMode and "discard" or "card"
        local selected=buttons.WB_MainGame_SkillCard_C
        if buttons.WB_ChoiseHandItem_Right_C then put("focus","proceed")
        elseif selected and selected:match("^Card_%d%d$") then
            local count,at=selected:match("^Card_(%d)(%d)$")
            put("focus",at)
            for i=1,tonumber(count) do
                local card=cards["Card_"..count..i]
                if card and valid(card.SkillData) then
                    local d=card.SkillData
                    if d.bIsFaceDown then put("card."..i,"?")
                    else
                        put("card."..i,d.ItemName:ToString())
                        put("required."..i,d.RequiredAlcohol)
                        put("usable."..i,card.CanSelect and not d.bIsSealed)
                    end
                end
            end
        else return emit("busy") end
    elseif not panels.WB_MainGame_DrinkResult_C and not panels.WB_PlayerAnimation_C then
        local sel=one("BCS_ActorSelectionSubsystem")
        if sel and sel:IsSelectionEnabled() then
            phase=panels.WB_Common_TrickCancelButton_C and "target" or "cup"
            local selected=sel:GetSelectedActor()
            if valid(selected) then put("selected",name(selected)) end
        end
    end
    if phase=="busy" then return emit("busy") end
    if phase=="cup" or phase=="target" or phase=="card" then
        local place=one("BP_GrassPlacementHandler_C")
        if not place then return emit("busy") end
        local count=0
        for _,side in ipairs({"Left","Center","Right"}) do
            local cup=place["GetGlass"..side](place)
            if valid(cup) then
                count=count+1
                put("glass."..side,name(cup))
                if data.selected==name(cup) and cup.bIsFocusing then put("focus",side) end
                if cup.bIsOpenedToPlayer and valid(cup.DrinkData) then put("revealed."..side,cup.DrinkData.Alcohol) end
            end
        end
        if phase~="card" and count==0 then return emit("busy") end
    end
    for _,w in ipairs(all("TextBlock")) do
        if visible(w) then
            local path=w:GetFullName()
            local key=name(w)
            local function within(panel) return panel and path:find("."..name(panel)..".",1,true) end
            if within(choice) and (key=="TextBox_Left" or key=="TextBox_Right" or key=="TextBox_UseCoin_Left_01") then
                put(key,w:GetText():ToString())
            elseif within(rule) and (key=="Text_Heading" or key=="00_Text_Main") then
                put("rule."..key,w:GetText():ToString())
            elseif within(hand) and data.focus~="proceed" and path:find(".WB_CommonDialogue.",1,true)
                and (key=="Text_Heading" or key=="00_Text_Main" or key=="00_Text_NeedValue_01" or key=="Text_TrickCost") then
                put("detail."..key,w:GetText():ToString())
            elseif within(panels.WB_MainGame_C) and path:find(".WB_Coin.",1,true) and key=="Money_text" then
                put("coins",w:GetText():ToString():gsub("[, ]",""))
            elseif within(panels.WB_MainGame_C) and path:find(".RoundTurnCount.",1,true) and
                (key=="TextBlock_Level" or key=="TextBlock_Round") then put(key,w:GetText():ToString())
            end
        end
    end
    return emit(phase)
end

local base=os.getenv("LOCALAPPDATA").."\\PukeyPilot\\"
local last=""
local function poll()
    local input=io.open(base.."observe.req","r")
    if not input then return end
    local id=input:read("*l")
    local command=input:read("*l") or ""
    input:close()
    if not id or #id~=32 or not id:match("^%x+$") or id==last then return end
    last=id
    local stamp=tonumber(command:match("^skip%-card (%d+)$"))
    local state=try(snapshot,stamp and math.abs(os.time()-stamp)<=1) or "blocked\nadapter error"
    local file=io.open(base.."observe.state","wb")
    if file then file:write(id,"\n",state,"\n",id);file:close() end
end
if LoopInGameThreadWithDelay then
    LoopInGameThreadWithDelay(150,function() try(poll) end)
else
    LoopAsync(200,function() ExecuteInGameThread(poll);return false end)
end
