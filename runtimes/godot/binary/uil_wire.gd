extends RefCounted

const MAX_STRINGS = 32768
const MAX_STRING_BYTES = 16384
const MAX_VALUES = 131072
const MAX_VALUE_DEPTH = 8
const MAX_VALUE_ENTRIES = 4096

enum { NIL, FALSE, TRUE, INTEGER, REAL, STRING, ARRAY, MAP }

var strings: Array[String] = []
var string_ids: Dictionary = {}
var error := ""
var _values := 0

class Reader:
	var data: PackedByteArray
	var pos: int
	var end: int
	var error := ""

	func _init(source: PackedByteArray, offset: int, length: int) -> void:
		data = source
		pos = offset
		end = offset + length

	func take(length: int) -> int:
		if not error.is_empty() or length < 0 or length > end - pos:
			error = "Section is truncated"
			return -1
		var start = pos
		pos += length
		return start

	func u8() -> int:
		var start = take(1)
		return data[start] if start >= 0 else -1

	func u32() -> int:
		var start = take(4)
		return data.decode_u32(start) if start >= 0 else -1

	func count(maximum: int, min_bytes: int) -> int:
		var result = u32()
		if result < 0 or result > maximum or result * min_bytes > end - pos:
			error = "Section count exceeds its limit or range"
			return 0
		return result

	func complete() -> bool:
		return error.is_empty() and pos == end

static func u32(output: PackedByteArray, number: int) -> void:
	var offset = output.size()
	output.resize(offset + 4)
	output.encode_u32(offset, number)

func string_id(value: String) -> int:
	if string_ids.has(value):
		return string_ids[value]
	if strings.size() >= MAX_STRINGS or value.to_utf8_buffer().size() > MAX_STRING_BYTES:
		error = "String limit exceeded"
		return 0
	var index = strings.size()
	strings.append(value)
	string_ids[value] = index
	return index

func string_at(reader: Reader) -> String:
	var index = reader.u32()
	if index < 0 or index >= strings.size():
		reader.error = "Invalid string reference"
		return ""
	return strings[index]

func write_strings() -> PackedByteArray:
	var output = PackedByteArray()
	u32(output, strings.size())
	for value in strings:
		var utf8 = value.to_utf8_buffer()
		u32(output, utf8.size())
		output.append_array(utf8)
	return output

func read_strings(reader: Reader) -> void:
	var count = reader.count(MAX_STRINGS, 4)
	for i in count:
		var length = reader.count(MAX_STRING_BYTES, 1)
		var start = reader.take(length)
		if start < 0:
			return
		var utf8 = reader.data.slice(start, start + length)
		var value = _decode_utf8(utf8)
		if value.to_utf8_buffer() != utf8 or string_ids.has(value):
			reader.error = "Invalid or duplicate UTF-8 string"
			return
		string_ids[value] = i
		strings.append(value)

func _decode_utf8(bytes: PackedByteArray) -> String:
	if bytes.size() >= 3 and bytes[0] == 0xef and bytes[1] == 0xbb and bytes[2] == 0xbf:
		# Godot skips a leading UTF-8 BOM. Here U+FEFF is part of the string value.
		var prefixed = PackedByteArray([0x20])
		prefixed.append_array(bytes)
		return prefixed.get_string_from_utf8().substr(1)
	return bytes.get_string_from_utf8()

func write_value(output: PackedByteArray, value: Variant, depth := 0) -> void:
	if not error.is_empty():
		return
	_values += 1
	if _values > MAX_VALUES or depth > MAX_VALUE_DEPTH:
		error = "Metadata limit exceeded"
		return
	match typeof(value):
		TYPE_NIL:
			output.append(NIL)
		TYPE_BOOL:
			output.append(TRUE if value else FALSE)
		TYPE_INT, TYPE_FLOAT:
			var integer = value is int
			if not integer and not is_finite(value):
				error = "Nonfinite metadata number"
				return
			output.append(INTEGER if integer else REAL)
			var offset = output.size()
			output.resize(offset + 8)
			if integer:
				output.encode_s64(offset, value)
			else:
				output.encode_double(offset, value)
		TYPE_STRING:
			output.append(STRING)
			u32(output, string_id(value))
		TYPE_ARRAY:
			if not _write_container(output, ARRAY, value.size()):
				return
			for element in value:
				write_value(output, element, depth + 1)
				if not error.is_empty():
					return
		TYPE_DICTIONARY:
			if not _write_container(output, MAP, value.size()):
				return
			for key in value:
				if not key is String:
					error = "Metadata map key must be a string"
					return
			var keys = value.keys()
			keys.sort()
			for key in keys:
				u32(output, string_id(key))
				write_value(output, value[key], depth + 1)
				if not error.is_empty():
					return
		_:
			error = "Unsupported metadata type"

func _write_container(output: PackedByteArray, type: int, count: int) -> bool:
	if count > MAX_VALUE_ENTRIES:
		error = "Metadata container limit exceeded"
		return false
	output.append(type)
	u32(output, count)
	return true

func read_value(reader: Reader, depth := 0) -> Variant:
	_values += 1
	if _values > MAX_VALUES or depth > MAX_VALUE_DEPTH:
		reader.error = "Metadata limit exceeded"
		return null
	match reader.u8():
		NIL:
			return null
		FALSE:
			return false
		TRUE:
			return true
		INTEGER:
			var start = reader.take(8)
			return reader.data.decode_s64(start) if start >= 0 else null
		REAL:
			var start = reader.take(8)
			if start >= 0:
				var number = reader.data.decode_double(start)
				if is_finite(number):
					return number
				reader.error = "Nonfinite metadata number"
			return null
		STRING:
			return string_at(reader)
		ARRAY:
			var result = []
			var count = reader.count(MAX_VALUE_ENTRIES, 1)
			for i in count:
				result.append(read_value(reader, depth + 1))
				if not reader.error.is_empty():
					return null
			return result
		MAP:
			var result = {}
			var count = reader.count(MAX_VALUE_ENTRIES, 5)
			for i in count:
				var key = string_at(reader)
				if result.has(key):
					reader.error = "Duplicate metadata key"
					return null
				var value = read_value(reader, depth + 1)
				if not reader.error.is_empty():
					return null
				result[key] = value
			return result
		_:
			reader.error = "Unknown metadata type or truncated section"
			return null
