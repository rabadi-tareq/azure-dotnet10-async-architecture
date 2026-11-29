@export()
@description('Type describing the user for redis.')
type RedisUser = {
  @description('The object id of the user.')
  objectId: string

  @description('The alias of the user')
  alias: string
}
