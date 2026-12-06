extends SceneTree
## Bake shoulder and digit calibration against the current imported MakeHuman rigs.
## Measured from the approved female Blender preview, in the imported skeleton's +Z-forward frame.
const SHOULDER_ELEVATION := -1.15
const SHOULDER_SWEEP := -3.2

func _initialize():
 var dir=get_script().resource_path.get_base_dir();var args=OS.get_cmdline_user_args()
 var output=ProjectSettings.globalize_path('res://assets/animations/motionbricks/source-rest') if args.is_empty() else args[0]
 var info=JSON.parse_string(FileAccess.get_file_as_string('res://assets/animations/motionbricks/poses.json'))
 var names=JSON.parse_string(FileAccess.get_file_as_string(dir+'/semantic.json'))
 for sex in ['female','male']:
  var donor=str_to_var(FileAccess.get_file_as_string(dir+'/'+sex+'.txt'));var actor=load('res://assets/characters/reference/%s/reference_%s.blend'%[sex,sex]).instantiate();var t=actor.get_node(sex.capitalize()+'/GeneralSkeleton');var skin=t.get_node(sex.capitalize()+'_body').skin
  var src=Skeleton3D.new();src.name='SOMA';var binds={}
  for j in skin.get_bind_count():
   var k=skin.get_bind_name(j);var bind=skin.get_bind_pose(j)
   if binds.has(k) or t.find_bone(k)<0 or not valid(bind):return fail('Invalid target bind '+str(k))
   binds[k]=bind
  if donor.size()!=t.get_bone_count() or names.size()!=77:return fail('Unexpected skeleton size')
  for k in donor:
   var b=t.find_bone(k)
   if b<0:return fail('Missing target bone '+k)
   var parent=t.get_bone_parent(b);var pn=t.get_bone_name(parent) if parent>=0 else ''
   if pn!=donor[k][0]:return fail('Parent mismatch '+k)
  var thumb_goals := aligned_thumb_goals(info, donor, binds)
  if thumb_goals.size() != 6:return fail('Missing thumb calibration for '+sex)
  for j in info.names.size():
   var n=names.get(info.names[j]);var pi=int(info.parents[j]);var r=info.rest[j]
   if n==null or src.find_bone(n)>=0 or pi>=j or (pi<0 and j!=0):return fail('Invalid canonical hierarchy')
   src.add_bone(n);src.set_bone_parent(j,pi);src.set_bone_rest(j,Transform3D(Basis(Quaternion(r[3],r[4],r[5],r[6]).normalized()),Vector3(r[0],r[1],r[2])))
   if not (n.ends_with('Distal') or n.ends_with('Intermediate') or n.ends_with('Proximal') or n.ends_with('Metacarpal')):continue
   var b=t.find_bone(n)
   if b<0:return fail('Missing digit '+n)
   var pn=t.get_bone_name(t.get_bone_parent(b))
   for k in [n,pn]:
    if not binds.has(k) or not valid(donor[k][2]) or not valid(donor[k][1]):return fail('Missing digit/parent bind '+k)
   var ak=t.get_bone_global_rest(b);var ap=t.get_bone_global_rest(t.find_bone(pn));var sp=src.get_bone_global_rest(pi).basis
   var goal=donor[n][1]*(donor[n][2]*binds[n].affine_inverse());var fp=donor[pn][1]*donor[pn][2]*binds[pn].affine_inverse()
   goal = thumb_goals.get(n, goal)
   fp = thumb_goals.get(pn, fp)
   var pos=Vector3(r[0],r[1],r[2])-(ap.basis.inverse()*sp).inverse()*((fp.affine_inverse()*goal).origin-t.get_bone_rest(b).origin)/t.motion_scale
   src.set_bone_rest(j,Transform3D(sp.inverse()*(ak.basis*goal.basis.inverse()).orthonormalized(),pos))
  if not calibrate_shoulders(src, t):return fail('Invalid shoulder chain for '+sex)
  var packed=PackedScene.new();var code=packed.pack(src)
  if code!=OK or ResourceSaver.save(packed,output+'/'+sex+'.tscn')!=OK:return fail('Cannot save '+sex)
  actor.free();src.free()
 quit()

func aligned_thumb_goals(info: Dictionary, donor: Dictionary, binds: Dictionary) -> Dictionary:
 var goals := {}
 for side in ["Left", "Right"]:
  var joints := [side + "ThumbMetacarpal", side + "ThumbProximal", side + "ThumbDistal"]
  var frames: Array[Transform3D] = []
  for joint in joints:
   if not binds.has(joint) or not donor.has(joint) or not valid(donor[joint][1]) or not valid(donor[joint][2]):
    return {}
   frames.append(donor[joint][1] * donor[joint][2] * binds[joint].affine_inverse())
  var hand: String = side + "Hand"
  var middle: String = side + "MiddleProximal"
  for joint in [hand, middle]:
   if not binds.has(joint) or not donor.has(joint) or not valid(donor[joint][1]) or not valid(donor[joint][2]):
    return {}
  var wrist: Transform3D = donor[hand][1] * donor[hand][2] * binds[hand].affine_inverse()
  var middle_base: Transform3D = donor[middle][1] * donor[middle][2] * binds[middle].affine_inverse()
  var thumb_offset := rest_offset(info, hand + "Thumb1")
  var palm := rest_offset(info, hand + "Middle1") + rest_offset(info, hand + "Middle2")
  if thumb_offset.is_zero_approx() or palm.is_zero_approx():
   return {}
  # Canonical SOMA rest bases are identity, so the local offsets also give rest-frame directions.
  # Scale the wrist-relative attachment to the MakeHuman palm and retain the donor thumb lengths.
  var origin := wrist.origin + thumb_offset * (middle_base.origin.distance_to(wrist.origin) / palm.length())
  for i in frames.size():
   var frame := frames[i]
   frame.origin = origin
   if i < frames.size() - 1:
    var direction := rest_offset(info, hand + "Thumb" + str(i + 2)).normalized()
    var donor_segment := frames[i + 1].origin - frames[i].origin
    if direction.is_zero_approx() or donor_segment.is_zero_approx():
     return {}
    frame.basis = Basis(Quaternion(donor_segment.normalized(), direction)) * frame.basis
    origin += direction * donor_segment.length()
   goals[joints[i]] = frame
 return goals

func rest_offset(info: Dictionary, name: String) -> Vector3:
 var index: int = info.names.find(name)
 if index < 0:
  return Vector3.ZERO
 var row: Array = info.rest[index]
 return Vector3(row[0], row[1], row[2])

func calibrate_shoulders(source: Skeleton3D, target: Skeleton3D) -> bool:
 var elevation := deg_to_rad(SHOULDER_ELEVATION)
 var sweep := deg_to_rad(SHOULDER_SWEEP)
 for side in ["Left", "Right"]:
  var shoulder := source.find_bone(side + "Shoulder")
  var arm := source.find_bone(side + "UpperArm")
  var target_shoulder := target.find_bone(side + "Shoulder")
  var target_arm := target.find_bone(side + "UpperArm")
  if min(shoulder, arm, target_shoulder, target_arm) < 0:
   return false
  if source.get_bone_parent(arm) != shoulder or target.get_bone_parent(target_arm) != target_shoulder:
   return false
  var segment := target.get_bone_global_rest(target_arm).origin - target.get_bone_global_rest(target_shoulder).origin
  if segment.length_squared() < 0.000001:
   return false
  var lateral := 1.0 if side == "Left" else -1.0
  var direction := Vector3(lateral * cos(sweep) * cos(elevation), sin(elevation), sin(sweep) * cos(elevation))
  # Native retargeting uses the inverse of the source rest frame. Preserve the
  # upper arm's global rest basis so the correction does not rotate the elbow and hand.
  var correction := Basis(Quaternion(direction, segment.normalized()))
  var shoulder_frame := correction * source.get_bone_global_rest(shoulder).basis
  var parent_frame := source.get_bone_global_rest(source.get_bone_parent(shoulder)).basis
  var arm_frame := source.get_bone_global_rest(arm).basis
  source.set_bone_rest(shoulder, Transform3D(parent_frame.inverse() * shoulder_frame, source.get_bone_rest(shoulder).origin))
  source.set_bone_rest(arm, Transform3D(shoulder_frame.inverse() * arm_frame, source.get_bone_rest(arm).origin))
 return true

func valid(x):return x is Transform3D and x.is_finite() and abs(x.basis.determinant())>0.000001
func fail(message):push_error(message);quit(1)
