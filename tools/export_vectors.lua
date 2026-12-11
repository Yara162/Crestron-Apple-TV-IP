-- Export the Q-SYS repo's test vectors (Lua tables) to JSON for the C# tests.
--
-- Run under Lua 5.3 from the Q-SYS repo root, so require() finds its src/:
--   cd /mnt/c/Claude/Q-SYS-Apple-TV-IP
--   lua5.3 /mnt/c/Claude/Crestron-Apple-TV-IP/tools/export_vectors.lua \
--          /mnt/c/Claude/Crestron-Apple-TV-IP/tests/vectors
--
-- Rules (see docs/superpowers/plans/2026-12-11-phase0-1-crypto-codecs.md, Task 2):
--   * one JSON array per vector file, one object per vector, same keys;
--   * a key ending in _lua loses the suffix; value_lua is called as
--     value_lua(opack, B, D, U) (as tests/test_opack.lua does) and written in
--     tagged form, other _lua values are written as plain JSON;
--   * tagged form: {"null":true} {"bool":b} {"int":"<decimal>"}
--     {"sized":"<decimal>","size":n} {"float":x} {"str":"..."} {"bytes":"<hex>"}
--     {"uuid":"<hex>"} {"array":[...]} {"dict":[[k,v],...]} (keys tagged, order kept);
--   * other integers outside +-2^53 are written as "0x..." (unsigned 64-bit hex);
--   * nil fields are omitted.

package.path = "src/?.lua;tests/?.lua;" .. package.path
local opack = require("codec.opack")

local out_dir = assert(arg[1], "usage: export_vectors.lua <output dir>")
local NAMES = { "aead", "hkdf", "ed25519", "srp", "tlv8", "opack", "bplist", "protobuf",
  "mdns", "datastream", "mrp_capture" }

local function unhex(h) return (h:gsub("..", function(b) return string.char(tonumber(b, 16)) end)) end
local function hex(s) return (s:gsub(".", function(c) return string.format("%02x", c:byte()) end)) end

local function jstring(s)
  return '"' .. s:gsub('[%c"\\]', function(c)
    local esc = { ['"'] = '\\"', ['\\'] = '\\\\', ['\n'] = '\\n', ['\r'] = '\\r', ['\t'] = '\\t' }
    return esc[c] or string.format("\\u%04x", c:byte())
  end) .. '"'
end

local LIMIT = 1 << 53

local function jnumber(n)
  if math.type(n) == "integer" then
    if n >= LIMIT or n <= -LIMIT then return jstring(string.format("0x%x", n)) end
    return tostring(n)
  end
  if n ~= n or n == math.huge or n == -math.huge then error("non-finite float") end
  local s = string.format("%.17g", n)
  if not s:find("[%.eE]") then s = s .. ".0" end
  return s
end

local function is_array(t)
  local n = 0
  for _ in pairs(t) do n = n + 1 end
  for i = 1, n do if t[i] == nil then return false end end
  return n > 0 or next(t) == nil
end

local plain -- forward

local function sorted_keys(t)
  local keys = {}
  for k in pairs(t) do keys[#keys + 1] = k end
  table.sort(keys, function(a, b)
    if type(a) == type(b) then return a < b end
    return type(a) == "number"
  end)
  return keys
end

function plain(v)
  local ty = type(v)
  if ty == "string" then return jstring(v) end
  if ty == "number" then return jnumber(v) end
  if ty == "boolean" then return tostring(v) end
  if ty == "table" then
    if is_array(v) and next(v) ~= nil then
      local parts = {}
      for i = 1, #v do parts[i] = plain(v[i]) end
      return "[" .. table.concat(parts, ",") .. "]"
    end
    local parts = {}
    for _, k in ipairs(sorted_keys(v)) do
      parts[#parts + 1] = jstring(tostring(k)) .. ":" .. plain(v[k])
    end
    return "{" .. table.concat(parts, ",") .. "}"
  end
  error("cannot write " .. ty .. " as JSON")
end

local function tagged(v)
  local kind = opack.kind(v)
  if kind == "null" then return '{"null":true}' end
  if kind == "bool" then return '{"bool":' .. tostring(v) .. '}' end
  if kind == "string" then return '{"str":' .. jstring(v) .. '}' end
  if kind == "float" then return '{"float":' .. jnumber(v) .. '}' end
  if kind == "bytes" then return '{"bytes":"' .. hex(v.data) .. '"}' end
  if kind == "uuid" then return '{"uuid":"' .. hex(v.data) .. '"}' end
  if kind == "int" then
    if type(v) == "table" then
      return string.format('{"sized":"%d","size":%d}', v.value, v.size)
    end
    return string.format('{"int":"%d"}', v)
  end
  if kind == "array" then
    local parts = {}
    for i = 1, #v do parts[i] = tagged(v[i]) end
    return '{"array":[' .. table.concat(parts, ",") .. ']}'
  end
  if kind == "dict" then
    local parts = {}
    for k, x in opack.pairs(v) do parts[#parts + 1] = "[" .. tagged(k) .. "," .. tagged(x) .. "]" end
    return '{"dict":[' .. table.concat(parts, ",") .. ']}'
  end
  error("unknown OPACK value " .. tostring(v))
end

local function B(h) return opack.bytes(unhex(h)) end
local function U(h) return unhex(h) end
local function D(pairs_)
  local d = opack.dict()
  for _, kv in ipairs(pairs_) do d[kv[1]] = kv[2] end
  return d
end

local function export_vector(v)
  local parts = {}
  for _, k in ipairs(sorted_keys(v)) do
    local x = v[k]
    local name, json = k, nil
    if k == "value_lua" then
      name, json = "value", tagged(x(opack, B, D, U))
    elseif k:sub(-4) == "_lua" then
      name, json = k:sub(1, -5), plain(x)
    else
      json = plain(x)
    end
    parts[#parts + 1] = jstring(name) .. ":" .. json
  end
  return "{" .. table.concat(parts, ",") .. "}"
end

for _, name in ipairs(NAMES) do
  local vectors = dofile("tests/vectors/" .. name .. ".lua")
  local lines = {}
  for i, v in ipairs(vectors) do lines[i] = "  " .. export_vector(v) end
  local f = assert(io.open(out_dir .. "/" .. name .. ".json", "w"))
  f:write("[\n", table.concat(lines, ",\n"), "\n]\n")
  f:close()
  print(string.format("%-12s %3d vectors", name, #vectors))
end
