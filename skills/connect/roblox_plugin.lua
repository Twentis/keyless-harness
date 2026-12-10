-- notion-code bridge for Roblox Studio.
-- Connects Studio to the local bridge (notion-code bridge) and runs the Luau code it sends, in the open place.
--
-- Install: copy this file into Studio's plugins folder and restart Studio.
--   Windows: %LOCALAPPDATA%\Roblox\Plugins
--   macOS:   ~/Documents/Roblox/Plugins
-- (Studio: Plugins tab > Plugins Folder opens it.) The "notion-code" button in the Plugins tab turns the connection on and off.

local HttpService = game:GetService("HttpService")
local RunService = game:GetService("RunService")
local ChangeHistoryService = game:GetService("ChangeHistoryService")

-- only the place being edited, not the copies made for a play test
if RunService:IsRunning() then
	return
end

local PORT = 8791
local URL = "http://localhost:" .. PORT
local MAX_OUTPUT = 100000

local enabled = plugin:GetSetting("NotionCodeBridgeEnabled") ~= false
local toolbar = plugin:CreateToolbar("notion-code")
local button = toolbar:CreateButton("notion-code", "Turn the notion-code connection on or off", "")
button.ClickableWhenViewportHidden = true
button:SetActive(enabled)
button.Click:Connect(function()
	enabled = not enabled
	plugin:SetSetting("NotionCodeBridgeEnabled", enabled)
	button:SetActive(enabled)
	print("notion-code bridge: " .. (if enabled then "on" else "off"))
end)

local function format(...)
	local n = select("#", ...)
	local parts = table.create(n)
	for i = 1, n do
		local value = select(i, ...)
		if type(value) == "table" then
			local ok, encoded = pcall(HttpService.JSONEncode, HttpService, value)
			parts[i] = if ok then encoded else tostring(value)
		else
			parts[i] = tostring(value)
		end
	end
	return table.concat(parts, " ")
end

local function runCode(code)
	local lines = {}
	local chunk, syntaxError = loadstring(code, "=notion-code")
	if not chunk then
		return false, "[error] " .. tostring(syntaxError)
	end

	-- print and warn still go to the Output window, and are also sent back to the agent
	local env = setmetatable({
		print = function(...)
			print(...)
			table.insert(lines, format(...))
		end,
		warn = function(...)
			warn(...)
			table.insert(lines, "[warn] " .. format(...))
		end,
	}, { __index = getfenv(chunk) })
	setfenv(chunk, env)

	-- one undo step for everything the code changes
	local recording = ChangeHistoryService:TryBeginRecording("notion-code")
	local results = table.pack(xpcall(chunk, function(err)
		return debug.traceback(tostring(err), 2)
	end))
	if recording then
		ChangeHistoryService:FinishRecording(recording, Enum.FinishRecordingOperation.Commit)
	end

	local ok = results[1]
	if not ok then
		table.insert(lines, "[error] " .. tostring(results[2]))
	elseif results.n > 1 then
		table.insert(lines, "=> " .. format(table.unpack(results, 2, results.n)))
	end

	local output = table.concat(lines, "\n")
	if #output > MAX_OUTPUT then
		output = string.sub(output, 1, MAX_OUTPUT) .. "\n… (output cut)"
	end
	return ok, output
end

local function request(method, path, body)
	local ok, response = pcall(function()
		return HttpService:RequestAsync({
			Url = URL .. path,
			Method = method,
			Headers = { ["Content-Type"] = "application/json", ["X-Bridge"] = "1" },
			Body = if body then HttpService:JSONEncode(body) else nil,
		})
	end)
	if ok then
		return response, nil
	end
	return nil, tostring(response)
end

local alive = true
plugin.Unloading:Connect(function()
	alive = false
end)

task.spawn(function()
	local warned = false
	while alive do
		if not enabled then
			task.wait(1)
			continue
		end
		local response, err = request("GET", "/poll?app=roblox")
		if response and response.StatusCode == 200 then
			local decoded, job = pcall(HttpService.JSONDecode, HttpService, response.Body)
			if decoded and type(job) == "table" and type(job.code) == "string" then
				local ok, output = runCode(job.code)
				request("POST", "/result", { id = job.id, ok = ok, output = output })
			end
		elseif response and response.StatusCode == 204 then
			-- nothing to run, ask again
		else
			-- "ConnectFail" only means the bridge is not started yet; anything else is worth showing once
			if err and not warned and not string.find(err, "ConnectFail") then
				warned = true
				warn("notion-code bridge: " .. err .. " — allow HTTP requests for this plugin (Plugins > Manage Plugins) or in Game Settings > Security.")
			end
			task.wait(3)
		end
	end
end)
